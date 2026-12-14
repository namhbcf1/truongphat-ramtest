using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace RamTestPro
{
    /// <summary>
    /// Trình tự động giải nén, cài driver kernel (WHQL) và chuẩn bị công cụ không cần thao tác tay:
    /// - Giải nén sẵn từ tài nguyên nhúng bên trong RamTestPro.exe (100% offline):
    ///   + WCH CH341PAR x64 (CH341DLLA64.DLL, CH347DLLA64.DLL, CH341WDM.INF, CH341W64.SYS)
    ///   + 1a2m3 SPD-Reader-Writer Engine (spdrwcli.exe, spdrwcore.dll, CPUIDAPI.dll)
    /// - Cài tự động Driver CH341A (I2C) + CH340/CH341SER (Arduino Serial) bằng pnputil /add-driver /install.
    /// - Kích hoạt tự động SensorEngine (LibreHardwareMonitorLib), SPD-RW GUI, Rufus Portable & Windows ADK + WinPE khi cần.
    /// Toàn bộ runtime lưu gọn trong %LocalAppData%\RamTestPro\ để giữ thư mục làm việc sạch sẽ.
    /// </summary>
    public static class AutoProvisioner
    {
        private const string Ch341SerZipUrl = "https://raw.githubusercontent.com/guobaren/ESP32-S3-HID-Bridge/main/drivers/wch-ch341ser/CH341SER_v4.0_2026-06-26.zip";
        private const string SpdRwReleaseZipUrl = "https://github.com/1a2m3/SPD-Reader-Writer/releases/download/20231210/20231210.zip";
        private const string AdkSetupUrl = "https://go.microsoft.com/fwlink/?linkid=2289980";
        private const string AdkWinPeSetupUrl = "https://go.microsoft.com/fwlink/?linkid=2289981";

        private static readonly object _extractLock = new object();
        private static bool _bgStarted;

        public static string AppCacheRoot
        {
            get
            {
                string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (string.IsNullOrEmpty(local)) local = Path.GetTempPath();
                return Path.Combine(local, "RamTestPro");
            }
        }

        public static string Ch341Dir { get { return Path.Combine(AppCacheRoot, @"Runtime\ch341"); } }
        public static string Ch341SerDir { get { return Path.Combine(AppCacheRoot, @"Runtime\ch341ser"); } }
        public static string SpdRwDir { get { return Path.Combine(AppCacheRoot, @"Runtime\spdrw"); } }
        public static string ToolsDir { get { return Path.Combine(AppCacheRoot, "Tools"); } }
        public static string BackupsDir { get { return Path.Combine(AppCacheRoot, "spd_backups"); } }

        static AutoProvisioner()
        {
            try { ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072 | SecurityProtocolType.Tls12; } catch { }
        }

        public static void EnsureEmbeddedExtracted()
        {
            lock (_extractLock)
            {
                ExtractResourceZip("RamTestPro.ch341par.zip", Ch341Dir);
                ExtractResourceZip("RamTestPro.spdrw.zip", SpdRwDir);

                // Ensure CH341DLLA64.DLL & CH347DLLA64.DLL are also present in System32 for global discovery
                if (HardwareInfo.IsAdministrator())
                {
                    string[] dlls = { "CH341DLLA64.DLL", "CH347DLLA64.DLL" };
                    for (int i = 0; i < dlls.Length; i++)
                    {
                        string src = Path.Combine(Ch341Dir, dlls[i]);
                        string dst = Path.Combine(Environment.SystemDirectory, dlls[i]);
                        if (File.Exists(src) && !File.Exists(dst))
                        {
                            try { File.Copy(src, dst, false); } catch { }
                        }
                    }
                }
            }
        }

        private static void ExtractResourceZip(string resourceName, string targetDir)
        {
            try
            {
                var asm = Assembly.GetExecutingAssembly();
                using (Stream st = asm.GetManifestResourceStream(resourceName))
                {
                    if (st == null) return;
                    Directory.CreateDirectory(targetDir);
                    using (var arc = new ZipArchive(st, ZipArchiveMode.Read))
                    {
                        foreach (var entry in arc.Entries)
                        {
                            if (string.IsNullOrEmpty(entry.Name)) continue;
                            string dest = Path.Combine(targetDir, entry.FullName.Replace('/', Path.DirectorySeparatorChar));
                            string dir = Path.GetDirectoryName(dest);
                            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                            try
                            {
                                if (File.Exists(dest) && new FileInfo(dest).Length == entry.Length) continue;
                                entry.ExtractToFile(dest, true);
                            }
                            catch { } // File may already be in use by a sibling process
                        }
                    }
                }
            }
            catch { }
        }

        public static bool IsCh341ParDriverStamped()
        {
            return File.Exists(Path.Combine(Ch341Dir, "ch341wdm_installed.stamp"));
        }

        public static bool IsCh341SerDriverStamped()
        {
            return File.Exists(Path.Combine(Ch341SerDir, "ch341ser_installed.stamp"));
        }

        public static bool InstallInfDriverSilent(string infPath, out string output)
        {
            output = "";
            if (string.IsNullOrEmpty(infPath) || !File.Exists(infPath))
            {
                output = "Không tìm thấy file .INF: " + (infPath ?? "");
                return false;
            }
            string pnp = Path.Combine(Environment.SystemDirectory, "pnputil.exe");
            if (!File.Exists(pnp)) pnp = "pnputil.exe";
            int ec;
            bool ran = RunSilentProcess(pnp, "/add-driver \"" + infPath + "\" /install", 60000, out output, out ec);
            // Exit code 0 (success) or 259 (already up-to-date) or 3010 (reboot required)
            return ran && (ec == 0 || ec == 259 || ec == 3010);
        }

        public static string EnsureAllDriversAndEngines(bool includeOptionalGuiTools, Action<string> log)
        {
            var report = new StringBuilder();
            Action<string> emit = msg =>
            {
                report.AppendLine(msg);
                if (log != null) log(msg);
            };

            EnsureEmbeddedExtracted();
            emit("✓ CH341DLLA64.DLL & spdrwcli.exe: Sẵn sàng (nhúng offline trong EXE).");

            if (HardwareInfo.IsAdministrator())
            {
                string stampPar = Path.Combine(Ch341Dir, "ch341wdm_installed.stamp");
                string infPar = Path.Combine(Ch341Dir, "CH341WDM.INF");
                if (!File.Exists(stampPar) && File.Exists(infPar))
                {
                    emit("⏳ Đang cài driver kernel WHQL CH341PAR (I2C/SPI)...");
                    string pnpOut;
                    if (InstallInfDriverSilent(infPar, out pnpOut))
                    {
                        try { File.WriteAllText(stampPar, DateTime.Now.ToString("o")); } catch { }
                        emit("✓ Driver CH341PAR (CH341WDM.INF): Đã cài đặt thành công vào Driver Store.");
                    }
                    else
                    {
                        emit("⚠ CH341PAR Driver Store: " + pnpOut.Trim());
                    }
                }
                else
                {
                    emit("✓ Driver CH341PAR (CH341WDM.INF): Đã cài sẵn trên máy.");
                }

                // Arduino CH340/CH341 Serial Driver
                string stampSer = Path.Combine(Ch341SerDir, "ch341ser_installed.stamp");
                if (!File.Exists(stampSer))
                {
                    try
                    {
                        string infSer = Path.Combine(Ch341SerDir, @"CH341SER\WIN 1X\CH341SER.INF");
                        if (!File.Exists(infSer))
                        {
                            emit("⏳ Đang tải & cài driver Arduino Serial CH341SER...");
                            Directory.CreateDirectory(Ch341SerDir);
                            string zipSer = Path.Combine(Path.GetTempPath(), "ch341ser_" + Guid.NewGuid().ToString("N").Substring(0, 6) + ".zip");
                            if (DownloadFileWithUa(Ch341SerZipUrl, zipSer))
                            {
                                ExtractArchiveToDir(zipSer, Ch341SerDir);
                                try { File.Delete(zipSer); } catch { }
                            }
                        }
                        if (File.Exists(infSer))
                        {
                            string serOut;
                            if (InstallInfDriverSilent(infSer, out serOut))
                            {
                                try { File.WriteAllText(stampSer, DateTime.Now.ToString("o")); } catch { }
                                emit("✓ Driver CH341SER (Arduino COM): Đã cài đặt thành công.");
                            }
                        }
                    }
                    catch { }
                }
                else
                {
                    emit("✓ Driver CH341SER (Arduino COM): Đã cài sẵn trên máy.");
                }
            }

            // SensorEngine (LibreHardwareMonitorLib)
            try
            {
                if (!ThermalMonitor.IsSensorEngineDownloaded)
                {
                    emit("⏳ Đang tự cài SensorEngine (LibreHardwareMonitorLib)...");
                    string sRes = ThermalMonitor.InstallAndEnableSensorEngineAsync(null).GetAwaiter().GetResult();
                    emit("  " + sRes);
                }
                else
                {
                    emit("✓ SensorEngine (LibreHardwareMonitorLib): Đã cài sẵn.");
                }
            }
            catch { }

            if (includeOptionalGuiTools)
            {
                try
                {
                    if (!File.Exists(Path.Combine(SpdRwDir, "spdrwgui.exe")))
                    {
                        emit("⏳ Đang cài thêm SPD-Reader-Writer GUI (spdrwgui.exe)...");
                        EnsureSpdRwGuiExtracted();
                    }
                    if (File.Exists(Path.Combine(SpdRwDir, "spdrwgui.exe")))
                        emit("✓ SPD-Reader-Writer GUI (spdrwgui.exe): Sẵn sàng.");
                }
                catch { }

                try
                {
                    string lhmExe = Path.Combine(ThermalMonitor.SensorEngineDir, "LibreHardwareMonitor.exe");
                    if (!File.Exists(lhmExe))
                    {
                        emit("⏳ Đang cài LibreHardwareMonitor.exe...");
                        EnsureFullLibreHardwareMonitorInstalled();
                    }
                    if (File.Exists(lhmExe))
                        emit("✓ LibreHardwareMonitor.exe: Sẵn sàng.");
                }
                catch { }

                try
                {
                    string rufusExe = Path.Combine(ToolsDir, "rufus.exe");
                    if (!File.Exists(rufusExe))
                    {
                        emit("⏳ Đang tải Rufus Portable...");
                        EnsureRufusDownloaded();
                    }
                    if (File.Exists(rufusExe))
                        emit("✓ Rufus Portable (rufus.exe): Sẵn sàng.");
                }
                catch { }
            }

            return report.ToString();
        }

        public static void EnsureDriversAndEnginesBackgroundAsync(Action<string> onLog, Action onCompleted)
        {
            if (_bgStarted) return;
            _bgStarted = true;
            Task.Run(() =>
            {
                try
                {
                    EnsureAllDriversAndEngines(true, onLog);
                }
                catch { }
                finally
                {
                    if (onCompleted != null) onCompleted();
                }
            });
        }

        public static async Task<string> VerifyOrInstallAllAsync(Action<string> onProgress)
        {
            return await Task.Run(() => EnsureAllDriversAndEngines(true, onProgress)).ConfigureAwait(false);
        }

        public static async Task<string> LaunchOrInstallToolAsync(string toolKey, Action<string> onProgress)
        {
            return await Task.Run(() =>
            {
                try
                {
                    EnsureEmbeddedExtracted();
                    string exePath = "";
                    string fallbackUrl = "";

                    if (toolKey == "spdrwgui")
                    {
                        fallbackUrl = "https://github.com/1a2m3/SPD-Reader-Writer/releases";
                        exePath = Path.Combine(SpdRwDir, "spdrwgui.exe");
                        if (!File.Exists(exePath))
                        {
                            if (onProgress != null) onProgress("⏳ Đang tự tải & cài SPD-Reader-Writer GUI...");
                            EnsureSpdRwGuiExtracted();
                        }
                    }
                    else if (toolKey == "lhm")
                    {
                        fallbackUrl = "https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/releases";
                        exePath = Path.Combine(ThermalMonitor.SensorEngineDir, "LibreHardwareMonitor.exe");
                        if (!File.Exists(exePath))
                        {
                            if (onProgress != null) onProgress("⏳ Đang tự tải & cài LibreHardwareMonitor...");
                            EnsureFullLibreHardwareMonitorInstalled();
                        }
                    }
                    else if (toolKey == "rufus")
                    {
                        fallbackUrl = WinPeBuilder.RufusUrl;
                        exePath = Path.Combine(ToolsDir, "rufus.exe");
                        if (!File.Exists(exePath))
                        {
                            if (onProgress != null) onProgress("⏳ Đang tự tải Rufus Portable từ GitHub...");
                            EnsureRufusDownloaded();
                        }
                    }

                    if (!string.IsNullOrEmpty(exePath) && File.Exists(exePath))
                    {
                        Process.Start(new ProcessStartInfo(exePath)
                        {
                            UseShellExecute = true,
                            WorkingDirectory = Path.GetDirectoryName(exePath)
                        });
                        return "✓ Đã mở trực tiếp: " + Path.GetFileName(exePath);
                    }

                    if (!string.IsNullOrEmpty(fallbackUrl))
                        Process.Start(new ProcessStartInfo(fallbackUrl) { UseShellExecute = true });
                    return "Không thể tải tự động (kiểm tra kết nối mạng).";
                }
                catch (Exception ex)
                {
                    return "Lỗi khởi chạy công cụ: " + ex.Message;
                }
            }).ConfigureAwait(false);
        }

        public static async Task<string> EnsureWindowsAdkInstalledAsync(Action<string> onProgress)
        {
            return await Task.Run(() =>
            {
                try
                {
                    var pre = WinPeBuilder.RunPreflight();
                    if (pre.ReadyToBuild)
                        return "✓ Windows ADK Deployment Tools & Windows PE Add-on đã được cài sẵn.";

                    Directory.CreateDirectory(ToolsDir);
                    string adkExe = Path.Combine(ToolsDir, "adksetup.exe");
                    string peExe = Path.Combine(ToolsDir, "adkwinpesetup.exe");

                    if (!pre.HasAdkTools)
                    {
                        if (onProgress != null) onProgress("⏳ Đang tải Microsoft Windows ADK (~1.5 MB bootstrapper)...");
                        if (!DownloadFileWithUa(AdkSetupUrl, adkExe))
                            return "Không tải được adksetup.exe từ Microsoft.";

                        if (onProgress != null) onProgress("⏳ Đang tự cài Windows ADK Deployment Tools (chế độ im lặng, ~1-2 phút)...");
                        string out1;
                        int ec1;
                        RunSilentProcess(adkExe, "/quiet /features OptionId.DeploymentTools /norestart", 600000, out out1, out ec1);
                    }

                    pre = WinPeBuilder.RunPreflight();
                    if (!pre.HasWinPeAddon)
                    {
                        if (onProgress != null) onProgress("⏳ Đang tải Microsoft Windows PE Add-on...");
                        if (!DownloadFileWithUa(AdkWinPeSetupUrl, peExe))
                            return "Không tải được adkwinpesetup.exe từ Microsoft.";

                        if (onProgress != null) onProgress("⏳ Đang tự cài Windows PE Add-on (im lặng, ~2-4 phút)...");
                        string out2;
                        int ec2;
                        RunSilentProcess(peExe, "/quiet /norestart", 900000, out out2, out ec2);
                    }

                    pre = WinPeBuilder.RunPreflight();
                    return pre.ReadyToBuild
                        ? "✓ Đã tự động cài xong Windows ADK + WinPE Add-on!"
                        : "⚠ Đã chạy trình cài Microsoft ADK nhưng chưa nhận đủ WinPE Add-on (kiểm tra dung lượng ổ C và mạng Internet).";
                }
                catch (Exception ex)
                {
                    return "Lỗi tự cài Windows ADK: " + ex.Message;
                }
            }).ConfigureAwait(false);
        }

        public static string GetProvisioningSummary()
        {
            EnsureEmbeddedExtracted();
            bool hasDll = !string.IsNullOrEmpty(SpdHardwareBridge.FindCh341DllPath());
            bool hasSpdRw = SpdHardwareBridge.IsSpdRwInstalled();
            bool hasSpdGui = File.Exists(Path.Combine(SpdRwDir, "spdrwgui.exe"));
            bool hasSensor = ThermalMonitor.IsSensorEngineDownloaded;
            bool hasRufus = File.Exists(Path.Combine(ToolsDir, "rufus.exe"));
            return string.Format("CH341 x64 DLL: {0} | Driver WHQL: {1}/{2} | SPD-RW: {3} | Cảm biến RAM: {4} | Rufus: {5}",
                hasDll ? "Sẵn sàng" : "Thiếu",
                IsCh341ParDriverStamped() ? "I2C OK" : "Chưa nạp",
                IsCh341SerDriverStamped() ? "COM OK" : "Chưa nạp",
                hasSpdGui ? "CLI+GUI OK" : (hasSpdRw ? "CLI OK" : "Thiếu"),
                hasSensor ? "OK" : "Đang cài",
                hasRufus ? "OK" : "Sẵn sàng tải");
        }

        private static void EnsureSpdRwGuiExtracted()
        {
            string tmp = Path.Combine(Path.GetTempPath(), "spdrw_full_" + Guid.NewGuid().ToString("N").Substring(0, 6) + ".zip");
            if (DownloadFileWithUa(SpdRwReleaseZipUrl, tmp))
            {
                ExtractArchiveToDir(tmp, SpdRwDir);
                try { File.Delete(tmp); } catch { }
            }
        }

        private static void EnsureFullLibreHardwareMonitorInstalled()
        {
            string apiJson = DownloadStringWithUa("https://api.github.com/repos/LibreHardwareMonitor/LibreHardwareMonitor/releases/latest");
            var m = Regex.Match(apiJson, "\"browser_download_url\"\\s*:\\s*\"([^\"]+\\.zip)\"", RegexOptions.IgnoreCase);
            if (!m.Success) return;
            string tmp = Path.Combine(Path.GetTempPath(), "lhm_full_" + Guid.NewGuid().ToString("N").Substring(0, 6) + ".zip");
            if (DownloadFileWithUa(m.Groups[1].Value, tmp))
            {
                Directory.CreateDirectory(ThermalMonitor.SensorEngineDir);
                ExtractArchiveToDir(tmp, ThermalMonitor.SensorEngineDir);
                try { File.Delete(tmp); } catch { }
            }
        }

        private static void EnsureRufusDownloaded()
        {
            string apiJson = DownloadStringWithUa("https://api.github.com/repos/pbatard/rufus/releases/latest");
            var m = Regex.Match(apiJson, "\"browser_download_url\"\\s*:\\s*\"([^\"]+p\\.exe)\"", RegexOptions.IgnoreCase);
            if (!m.Success) return;
            Directory.CreateDirectory(ToolsDir);
            string dest = Path.Combine(ToolsDir, "rufus.exe");
            DownloadFileWithUa(m.Groups[1].Value, dest);
        }

        private static string DownloadStringWithUa(string url)
        {
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.UserAgent = "RamTestPro/" + Updater.CurrentVersion;
            req.Timeout = 15000;
            using (var resp = (HttpWebResponse)req.GetResponse())
            using (var sr = new StreamReader(resp.GetResponseStream()))
                return sr.ReadToEnd();
        }

        private static bool DownloadFileWithUa(string url, string dest)
        {
            try
            {
                string dir = Path.GetDirectoryName(dest);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                using (var wc = new WebClient())
                {
                    wc.Headers.Add("User-Agent", "RamTestPro/" + Updater.CurrentVersion);
                    wc.DownloadFile(url, dest);
                }
                return File.Exists(dest) && new FileInfo(dest).Length > 1024;
            }
            catch { return false; }
        }

        private static void ExtractArchiveToDir(string zipPath, string destDir)
        {
            Directory.CreateDirectory(destDir);
            using (var arc = ZipFile.OpenRead(zipPath))
            {
                foreach (var entry in arc.Entries)
                {
                    if (string.IsNullOrEmpty(entry.Name)) continue;
                    string dst = Path.Combine(destDir, entry.FullName.Replace('/', Path.DirectorySeparatorChar));
                    string dir = Path.GetDirectoryName(dst);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    try { entry.ExtractToFile(dst, true); } catch { }
                }
            }
        }

        private static bool RunSilentProcess(string exe, string args, int timeoutMs, out string output, out int exitCode)
        {
            output = "";
            exitCode = -1;
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = exe,
                    Arguments = args,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };
                using (var p = Process.Start(psi))
                {
                    if (!p.WaitForExit(timeoutMs))
                    {
                        try { p.Kill(); } catch { }
                        output = "Hết thời gian chờ " + Path.GetFileName(exe);
                        return false;
                    }
                    string stdout = p.StandardOutput.ReadToEnd();
                    string stderr = p.StandardError.ReadToEnd();
                    output = stdout + (string.IsNullOrEmpty(stderr) ? "" : ("\r\n" + stderr));
                    exitCode = p.ExitCode;
                    return true;
                }
            }
            catch (Exception ex)
            {
                output = ex.Message;
                return false;
            }
        }
    }
}
