using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace RamTestPro
{
    public enum SpdBridgeTargetType
    {
        Ch341AUsb = 0,
        ArduinoSpdRw = 1,
        MainboardSmbus = 2
    }

    public class SpdBridgeTarget
    {
        public SpdBridgeTargetType Type { get; set; }
        public string Id { get; set; }
        public string CliArg { get; set; }
        public string DisplayName { get; set; }
        public string Detail { get; set; }
        public bool IsAvailable { get; set; }

        public SpdBridgeTarget()
        {
            Id = "";
            CliArg = "";
            DisplayName = "";
            Detail = "";
        }

        public override string ToString()
        {
            return DisplayName;
        }
    }

    public class SpdBridgeResult
    {
        public bool Success { get; set; }
        public string Message { get; set; }
        public byte[] Data { get; set; }
        public string BackupPath { get; set; }
        public bool IsRswpLocked { get; set; }
        public List<byte> FoundAddresses { get; set; }

        public SpdBridgeResult()
        {
            Message = "";
            BackupPath = "";
            FoundAddresses = new List<byte>();
        }
    }

    /// <summary>
    /// Cầu nối phần cứng Đọc/Nạp SPD trực tiếp cho RAM không lên hình:
    /// 1) Mạch CH341A USB-I2C x64 qua CH341DLLA64.DLL (tự chuyển SPA0/SPA1 cho DDR4 EE1004, bảo vệ áp DDR5 SPD5118).
    /// 2) Arduino SPD-Reader-Writer (cổng COM, hỗ trợ xung VHV xóa khóa ghi RSWP & nạp DDR3/4/5).
    /// 3) SMBus Mainboard (đọc mẹo Dual-Slot khi cắm kèm 1 thanh RAM sống làm mồi).
    /// </summary>
    public static class SpdHardwareBridge
    {
        private const string SpdRwDownloadUrl = "https://github.com/1a2m3/SPD-Reader-Writer/releases/download/20231210/20231210.zip";

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr LoadLibrary(string lpFileName);

        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, ExactSpelling = true, SetLastError = true)]
        private static extern IntPtr GetProcAddress(IntPtr hModule, string procName);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate IntPtr Ch341OpenDeviceFn(uint iIndex);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void Ch341CloseDeviceFn(uint iIndex);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate bool Ch341SetStreamFn(uint iIndex, uint iMode);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate bool Ch341StreamI2CFn(uint iIndex, uint iWriteLength, byte[] iWriteBuffer, uint iReadLength, byte[] oReadBuffer);

        private static readonly object _ch341Lock = new object();
        private static IntPtr _ch341Mod = IntPtr.Zero;
        private static string _ch341DllPath = "";
        private static Ch341OpenDeviceFn _fnOpen;
        private static Ch341CloseDeviceFn _fnClose;
        private static Ch341SetStreamFn _fnSetStream;
        private static Ch341StreamI2CFn _fnStreamI2C;

        public static string SpdRwToolsDir
        {
            get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"tools\spdrw"); }
        }

        public static string SpdRwCliPath
        {
            get { return Path.Combine(SpdRwToolsDir, "spdrwcli.exe"); }
        }

        public static string BackupDir
        {
            get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "spd_backups"); }
        }

        public static bool IsSpdRwInstalled()
        {
            return File.Exists(SpdRwCliPath) && File.Exists(Path.Combine(SpdRwToolsDir, "spdrwcore.dll"));
        }

        public static string FindCh341DllPath()
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string[] candidates = new string[]
            {
                Path.Combine(baseDir, "CH341DLLA64.DLL"),
                Path.Combine(baseDir, @"tools\CH341DLLA64.DLL"),
                Path.Combine(baseDir, @"tools\ch341\CH341DLLA64.DLL"),
                Path.Combine(Environment.SystemDirectory, "CH341DLLA64.DLL")
            };
            for (int i = 0; i < candidates.Length; i++)
            {
                if (File.Exists(candidates[i])) return candidates[i];
            }
            return "";
        }

        private static bool EnsureCh341Loaded(out string err)
        {
            lock (_ch341Lock)
            {
                if (_fnOpen != null && _fnClose != null && _fnSetStream != null && _fnStreamI2C != null)
                {
                    err = "";
                    return true;
                }

                string path = FindCh341DllPath();
                if (string.IsNullOrEmpty(path))
                {
                    err = "Chưa có driver/thư viện 64-bit CH341DLLA64.DLL (cài CH341PAR.EXE của WCH hoặc chép CH341DLLA64.DLL vào thư mục cạnh RamTestPro.exe).";
                    return false;
                }

                _ch341Mod = LoadLibrary(path);
                if (_ch341Mod == IntPtr.Zero)
                {
                    err = "Không nạp được " + path + " (lỗi Win32 #" + Marshal.GetLastWin32Error() + "). Hãy cài bản 64-bit CH341PAR.EXE.";
                    return false;
                }
                _ch341DllPath = path;

                IntPtr pOpen = GetProcAddress(_ch341Mod, "CH341OpenDevice");
                IntPtr pClose = GetProcAddress(_ch341Mod, "CH341CloseDevice");
                IntPtr pStreamMode = GetProcAddress(_ch341Mod, "CH341SetStream");
                IntPtr pI2c = GetProcAddress(_ch341Mod, "CH341StreamI2C");
                if (pOpen == IntPtr.Zero || pClose == IntPtr.Zero || pStreamMode == IntPtr.Zero || pI2c == IntPtr.Zero)
                {
                    err = "File CH341DLLA64.DLL thiếu hàm CH341StreamI2C.";
                    return false;
                }

                _fnOpen = (Ch341OpenDeviceFn)Marshal.GetDelegateForFunctionPointer(pOpen, typeof(Ch341OpenDeviceFn));
                _fnClose = (Ch341CloseDeviceFn)Marshal.GetDelegateForFunctionPointer(pClose, typeof(Ch341CloseDeviceFn));
                _fnSetStream = (Ch341SetStreamFn)Marshal.GetDelegateForFunctionPointer(pStreamMode, typeof(Ch341SetStreamFn));
                _fnStreamI2C = (Ch341StreamI2CFn)Marshal.GetDelegateForFunctionPointer(pI2c, typeof(Ch341StreamI2CFn));
                err = "";
                return true;
            }
        }

        public static List<string> EnumerateSerialPorts()
        {
            var ports = new List<string>();
            try
            {
                using (RegistryKey key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DEVICEMAP\SERIALCOMM"))
                {
                    if (key != null)
                    {
                        string[] names = key.GetValueNames();
                        for (int i = 0; i < names.Length; i++)
                        {
                            object v = key.GetValue(names[i]);
                            if (v != null)
                            {
                                string p = v.ToString().Trim();
                                if (!string.IsNullOrEmpty(p) && !ports.Contains(p)) ports.Add(p);
                            }
                        }
                    }
                }
            }
            catch { }
            ports.Sort(StringComparer.OrdinalIgnoreCase);
            return ports;
        }

        public static List<SpdBridgeTarget> DiscoverTargets()
        {
            var list = new List<SpdBridgeTarget>();

            // 1. CH341A USB x64 probe
            string chErr;
            bool chPlugged = false;
            string chDetail = "Chưa có CH341DLLA64.DLL";
            if (EnsureCh341Loaded(out chErr))
            {
                try
                {
                    IntPtr h = _fnOpen(0);
                    if (h != IntPtr.Zero && h.ToInt64() != -1L)
                    {
                        chPlugged = true;
                        chDetail = "Đã nhận mạch CH341A USB #0 (" + Path.GetFileName(_ch341DllPath) + ")";
                        _fnClose(0);
                    }
                    else
                    {
                        chDetail = "Đã có DLL — chưa cắm mạch CH341A (chế độ I2C/EEPROM, tháo jumper 1-2 hoặc dùng đế DDR3/DDR4)";
                    }
                }
                catch (Exception ex) { chDetail = ex.Message; }
            }
            else
            {
                chDetail = chErr;
            }

            list.Add(new SpdBridgeTarget
            {
                Type = SpdBridgeTargetType.Ch341AUsb,
                Id = "CH341:0",
                CliArg = "0",
                DisplayName = (chPlugged ? "● CH341A USB #0 (Đã kết nối)" : "○ CH341A USB #0 (I2C 24C02 / EE1004)"),
                Detail = chDetail,
                IsAvailable = chPlugged
            });

            // 2. If spdrwcli.exe installed, probe native Arduino SPD-RW & Mainboard SMBus
            bool foundSmbus = false;
            var foundCom = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (IsSpdRwInstalled())
            {
                string findOut;
                int ec;
                if (RunSpdRwCli("/find", 6000, out findOut, out ec))
                {
                    string[] lines = findOut.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                    for (int i = 0; i < lines.Length; i++)
                    {
                        string ln = lines[i].Trim();
                        Match mCom = Regex.Match(ln, @"Serial Port:\s*(COM\d+(?::\d+)?)", RegexOptions.IgnoreCase);
                        if (mCom.Success)
                        {
                            string port = mCom.Groups[1].Value.ToUpperInvariant();
                            foundCom.Add(port);
                            list.Add(new SpdBridgeTarget
                            {
                                Type = SpdBridgeTargetType.ArduinoSpdRw,
                                Id = "ARDUINO:" + port,
                                CliArg = port,
                                DisplayName = "● Arduino SPD-Reader-Writer (" + port + ")",
                                Detail = "Đã xác thực firmware SPD-RW — hỗ trợ đọc/nạp & xóa khóa RSWP",
                                IsAvailable = true
                            });
                        }

                        Match mBus = Regex.Match(ln, @"Found SMBus #\s*(\d+)\s*(.*)", RegexOptions.IgnoreCase);
                        if (mBus.Success)
                        {
                            foundSmbus = true;
                            string busId = mBus.Groups[1].Value;
                            string busDesc = mBus.Groups[2].Value.Trim();
                            list.Add(new SpdBridgeTarget
                            {
                                Type = SpdBridgeTargetType.MainboardSmbus,
                                Id = "SMBUS:" + busId,
                                CliArg = busId,
                                DisplayName = "● Mainboard SMBus #" + busId + " " + busDesc,
                                Detail = "Đọc trực tiếp khe RAM trên main (dùng mẹo cắm kèm 1 thanh sống làm mồi)",
                                IsAvailable = true
                            });
                        }
                    }
                }
            }

            // Always list physical COM ports as Arduino candidates + SMBus #0 placeholder so user knows options
            var ports = EnumerateSerialPorts();
            for (int i = 0; i < ports.Count; i++)
            {
                if (foundCom.Contains(ports[i])) continue;
                list.Add(new SpdBridgeTarget
                {
                    Type = SpdBridgeTargetType.ArduinoSpdRw,
                    Id = "ARDUINO:" + ports[i],
                    CliArg = ports[i],
                    DisplayName = "○ Cổng Serial " + ports[i] + " (Arduino SPD-RW)",
                    Detail = IsSpdRwInstalled() ? "Cổng COM sẵn sàng kiểm tra firmware SPD-RW" : "Cần bấm 'Tải Engine SPD-RW' (~420 KB) để giao tiếp",
                    IsAvailable = false
                });
            }

            if (!foundSmbus)
            {
                list.Add(new SpdBridgeTarget
                {
                    Type = SpdBridgeTargetType.MainboardSmbus,
                    Id = "SMBUS:0",
                    CliArg = "0",
                    DisplayName = "○ Mainboard SMBus #0 (Mẹo Dual-Slot / Thanh mồi)",
                    Detail = IsSpdRwInstalled()
                        ? "Không quét được SMBus chipset Intel/AMD đời mới hoặc thiếu driver SMBus"
                        : "Bấm 'Tải Engine SPD-RW' (~420 KB) để quét I2C/SMBus trực tiếp trên mainboard",
                    IsAvailable = false
                });
            }

            return list;
        }

        public static string GetStatusSummary()
        {
            bool hasSpdRw = IsSpdRwInstalled();
            string chDll = FindCh341DllPath();
            var ports = EnumerateSerialPorts();
            return string.Format("CH341 x64 DLL: {0} | SPD-RW Engine: {1} | COM Ports: {2}",
                string.IsNullOrEmpty(chDll) ? "Chưa có" : "Sẵn sàng",
                hasSpdRw ? "Đã cài" : "Chưa tải",
                ports.Count > 0 ? string.Join(", ", ports.ToArray()) : "Không có");
        }

        public static async Task<string> InstallSpdRwEngineAsync(Action<string> onProgress)
        {
            if (IsSpdRwInstalled())
                return "Đã cài sẵn SPD-Reader-Writer CLI (" + SpdRwCliPath + ").";

            try
            {
                Directory.CreateDirectory(SpdRwToolsDir);
                string zipPath = Path.Combine(Path.GetTempPath(), "spdrw_20231210.zip");
                if (onProgress != null) onProgress("Đang tải SPD-Reader-Writer (422 KB) từ GitHub 1a2m3...");

                ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072 | SecurityProtocolType.Tls12;
                using (var wc = new WebClient())
                {
                    wc.Headers.Add("User-Agent", "RamTestPro/" + Updater.CurrentVersion);
                    await wc.DownloadFileTaskAsync(new Uri(SpdRwDownloadUrl), zipPath).ConfigureAwait(false);
                }

                if (onProgress != null) onProgress("Đang giải nén spdrwcli.exe & spdrwcore.dll...");
                using (var archive = ZipFile.OpenRead(zipPath))
                {
                    foreach (var entry in archive.Entries)
                    {
                        if (string.IsNullOrEmpty(entry.Name)) continue;
                        string dest = Path.Combine(SpdRwToolsDir, entry.FullName.Replace('/', Path.DirectorySeparatorChar));
                        string dir = Path.GetDirectoryName(dest);
                        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                        entry.ExtractToFile(dest, true);
                    }
                }
                try { File.Delete(zipPath); } catch { }

                if (IsSpdRwInstalled())
                    return "Đã tải và kích hoạt thành công SPD-Reader-Writer Engine tại:\r\n" + SpdRwToolsDir;
                return "Đã giải nén xong nhưng thiếu spdrwcli.exe.";
            }
            catch (Exception ex)
            {
                return "Lỗi tải SPD-Reader-Writer Engine: " + ex.Message;
            }
        }

        public static SpdBridgeResult ScanAddresses(SpdBridgeTarget target)
        {
            var res = new SpdBridgeResult();
            if (target == null)
            {
                res.Message = "Chưa chọn mạch nạp hoặc SMBus.";
                return res;
            }

            if (target.Type == SpdBridgeTargetType.Ch341AUsb)
                return ScanCh341Addresses(0);

            if (!IsSpdRwInstalled())
            {
                res.Message = "Chưa tải SPD-Reader-Writer Engine. Hãy bấm nút 'Tải Engine SPD-RW' trước.";
                return res;
            }

            string output;
            int ec;
            if (!RunSpdRwCli("/scan " + target.CliArg, 12000, out output, out ec))
            {
                res.Message = "Không chạy được spdrwcli /scan: " + output;
                return res;
            }

            string[] lines = output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < lines.Length; i++)
            {
                Match m = Regex.Match(lines[i], @"address:\s*(\d+)", RegexOptions.IgnoreCase);
                if (m.Success)
                {
                    int dec;
                    if (int.TryParse(m.Groups[1].Value, out dec) && dec >= 0x50 && dec <= 0x57)
                        res.FoundAddresses.Add((byte)dec);
                }
            }

            res.Success = res.FoundAddresses.Count > 0;
            if (res.Success)
            {
                var labels = new List<string>();
                for (int i = 0; i < res.FoundAddresses.Count; i++)
                    labels.Add(string.Format("0x{0:X2} ({1})", res.FoundAddresses[i], res.FoundAddresses[i]));
                res.Message = "Tìm thấy chip SPD tại địa chỉ: " + string.Join(", ", labels.ToArray());
            }
            else
            {
                res.Message = "Quét xong nhưng chưa thấy chip SPD nào:\r\n" + output.Trim();
            }
            return res;
        }

        public static SpdBridgeResult ReadSpd(SpdBridgeTarget target, byte addr7Bit, int ddrSizeHint, bool allowDdr5Ch341Adapter)
        {
            var res = new SpdBridgeResult();
            if (target == null)
            {
                res.Message = "Chưa chọn thiết bị đọc.";
                return res;
            }

            if (target.Type == SpdBridgeTargetType.Ch341AUsb)
                return ReadSpdCh341(0, addr7Bit, ddrSizeHint, allowDdr5Ch341Adapter);

            if (!IsSpdRwInstalled())
            {
                res.Message = "Chưa tải SPD-Reader-Writer Engine.";
                return res;
            }

            string tmp = Path.Combine(Path.GetTempPath(), "rtp_spd_read_" + Guid.NewGuid().ToString("N").Substring(0, 6) + ".bin");
            try
            {
                string cmd = string.Format("/read {0} {1} \"{2}\" /silent /nocolor", target.CliArg, (int)addr7Bit, tmp);
                string output;
                int ec;
                RunSpdRwCli(cmd, 20000, out output, out ec);
                if (File.Exists(tmp))
                {
                    byte[] raw = File.ReadAllBytes(tmp);
                    if (raw.Length >= 128)
                    {
                        res.Success = true;
                        res.Data = raw;
                        res.BackupPath = SaveTimestampedBackup(raw, string.Format("{0}_0x{1:X2}", target.CliArg.Replace(":", "_"), addr7Bit));
                        res.Message = string.Format("Đọc thành công {0} byte từ {1} @ 0x{2:X2} ({3}).\r\nĐã tự động lưu backup: {4}",
                            raw.Length, target.DisplayName, addr7Bit, (int)addr7Bit, res.BackupPath);
                        return res;
                    }
                }
                res.Message = "Không đọc được SPD từ " + target.CliArg + " @ 0x" + addr7Bit.ToString("X2") + ":\r\n" + output.Trim();
                return res;
            }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
        }

        public static SpdBridgeResult ClearRswp(SpdBridgeTarget target, byte addr7Bit)
        {
            var res = new SpdBridgeResult();
            if (target == null)
            {
                res.Message = "Chưa chọn mạch nạp.";
                return res;
            }
            if (target.Type != SpdBridgeTargetType.ArduinoSpdRw)
            {
                res.Message = "Chức năng xóa khóa ghi RSWP (cấp xung cao áp VHV 9V vào chân SA0) CHỈ thực hiện được qua mạch Arduino SPD-Reader-Writer (hoặc máy nạp RT809H). Mạch CH341A thường và SMBus mainboard không tạo được xung VHV.";
                return res;
            }
            if (!IsSpdRwInstalled())
            {
                res.Message = "Chưa tải SPD-Reader-Writer Engine.";
                return res;
            }

            string output;
            int ec;
            string cmd = string.Format("/disablewriteprotection {0} {1}", target.CliArg, (int)addr7Bit);
            RunSpdRwCli(cmd, 15000, out output, out ec);
            res.Success = output.IndexOf("disabled", StringComparison.OrdinalIgnoreCase) >= 0;
            res.Message = output.Trim();
            return res;
        }

        public static SpdBridgeResult WriteSpd(SpdBridgeTarget target, byte addr7Bit, byte[] data, bool allowDdr5Ch341Adapter, Action<string> log)
        {
            var res = new SpdBridgeResult();
            if (data == null || data.Length < 128)
            {
                res.Message = "Dữ liệu SPD nạp vào không hợp lệ (< 128 byte).";
                return res;
            }
            if (target == null)
            {
                res.Message = "Chưa chọn mạch nạp.";
                return res;
            }

            if (target.Type == SpdBridgeTargetType.Ch341AUsb)
                return WriteSpdCh341(0, addr7Bit, data, allowDdr5Ch341Adapter, log);

            if (target.Type == SpdBridgeTargetType.MainboardSmbus)
            {
                res.Message = "An toàn phần cứng: không nạp đè trực tiếp qua Mainboard SMBus trên Windows (spdrwcli chỉ cho phép ghi an toàn qua mạch Arduino SPD-Reader-Writer hoặc CH341A rời). Hãy xuất file .bin rồi nạp bằng mạch nạp ngoài.";
                return res;
            }

            if (!IsSpdRwInstalled())
            {
                res.Message = "Chưa tải SPD-Reader-Writer Engine.";
                return res;
            }

            // Safety backup before overwriting
            var existing = ReadSpd(target, addr7Bit, data.Length, allowDdr5Ch341Adapter);
            if (existing.Success)
                res.BackupPath = existing.BackupPath;

            string tmp = Path.Combine(Path.GetTempPath(), "rtp_spd_write_" + Guid.NewGuid().ToString("N").Substring(0, 6) + ".bin");
            try
            {
                File.WriteAllBytes(tmp, data);
                if (log != null) log("Đang ghi " + data.Length + " byte qua Arduino " + target.CliArg + "...");
                string cmd = string.Format("/write {0} {1} \"{2}\" /silent /nocolor", target.CliArg, (int)addr7Bit, tmp);
                string output;
                int ec;
                RunSpdRwCli(cmd, 45000, out output, out ec);

                var verify = ReadSpd(target, addr7Bit, data.Length, allowDdr5Ch341Adapter);
                if (!verify.Success || verify.Data == null)
                {
                    res.Message = "Ghi xong nhưng đọc kiểm tra lại thất bại:\r\n" + output.Trim();
                    return res;
                }

                var diffs = SpdAnalyzer.DiffSpdBytes(data, verify.Data);
                if (diffs.Count == 0)
                {
                    res.Success = true;
                    res.Data = verify.Data;
                    res.Message = string.Format("✓ NẠP & XÁC MINH KHỚP 100% ({0} byte) tại {1} @ 0x{2:X2}!", data.Length, target.CliArg, addr7Bit);
                    return res;
                }

                res.IsRswpLocked = true;
                res.Message = string.Format("⚠ Còn lệch {0} byte sau khi nạp (nghi chip đang khóa ghi RSWP). Hãy bấm 'Xóa RSWP' trước rồi nạp lại.\r\nLog: {1}",
                    diffs.Count, output.Trim());
                return res;
            }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
        }

        public static string ExportArduinoFirmware(string destDir)
        {
            if (!IsSpdRwInstalled())
                return "Chưa tải SPD-Reader-Writer Engine. Hãy bấm 'Tải Engine SPD-RW' trước rồi xuất code Arduino.";
            Directory.CreateDirectory(destDir);
            string output;
            int ec;
            RunSpdRwCli("/firmware \"" + destDir + "\"", 10000, out output, out ec);
            string inoPath = Path.Combine(destDir, @"SpdReaderWriter\SpdReaderWriter.ino");
            if (File.Exists(inoPath))
                return "Đã xuất mã nguồn mạch nạp Arduino tại:\r\n" + inoPath + "\r\nNạp file này vào Arduino Nano/Uno R3 rồi cắm thanh RAM theo sơ đồ của dự án 1a2m3/SPD-Reader-Writer.";
            return "Kết quả xuất firmware:\r\n" + output.Trim();
        }

        // =========================================================================
        // Direct CH341A x64 I2C Implementation (24C02 / EE1004 SPA0-SPA1 / SPD5118)
        // =========================================================================

        private static SpdBridgeResult ScanCh341Addresses(uint devIdx)
        {
            var res = new SpdBridgeResult();
            string err;
            if (!EnsureCh341Loaded(out err))
            {
                res.Message = err;
                return res;
            }

            lock (_ch341Lock)
            {
                IntPtr h = _fnOpen(devIdx);
                if (h == IntPtr.Zero || h.ToInt64() == -1L)
                {
                    res.Message = "Không mở được mạch CH341A USB #" + devIdx + ". Kiểm tra cáp USB, chọn đúng chế độ I2C (chân 1-2 không chập SPI) và cài driver CH341PAR.";
                    return res;
                }
                try
                {
                    _fnSetStream(devIdx, 1); // 100 kHz
                    byte[] sample = new byte[16];
                    for (byte addr = 0x50; addr <= 0x57; addr++)
                    {
                        byte wAddr = (byte)(addr << 1);
                        byte rAddr = (byte)(wAddr | 1);
                        if (!_fnStreamI2C(devIdx, 2, new byte[] { wAddr, 0x00 }, 0, null)) continue;
                        if (!_fnStreamI2C(devIdx, 1, new byte[] { rAddr }, (uint)sample.Length, sample)) continue;
                        bool allFf = true;
                        for (int k = 0; k < sample.Length; k++)
                            if (sample[k] != 0xFF) { allFf = false; break; }
                        if (!allFf) res.FoundAddresses.Add(addr);
                    }
                    res.Success = res.FoundAddresses.Count > 0;
                    if (res.Success)
                    {
                        var labels = new List<string>();
                        for (int i = 0; i < res.FoundAddresses.Count; i++)
                            labels.Add(string.Format("0x{0:X2}", res.FoundAddresses[i]));
                        res.Message = "CH341A tìm thấy chip SPD tại: " + string.Join(", ", labels.ToArray());
                    }
                    else
                    {
                        res.Message = "CH341A mở OK nhưng không thấy dữ liệu tại 0x50..0x57 (bus đọc toàn 0xFF — kiểm tra kẹp SOP8/đế RAM, tiếp xúc chân 5 SDA / 6 SCL, hoặc nếu chip bị xóa trắng 0xFF hãy thử Đọc trực tiếp 0x50).";
                    }
                    return res;
                }
                finally { _fnClose(devIdx); }
            }
        }

        private static SpdBridgeResult ReadSpdCh341(uint devIdx, byte addr7Bit, int byteLen, bool allowDdr5WithAdapter)
        {
            var res = new SpdBridgeResult();
            if (byteLen >= 1024 && !allowDdr5WithAdapter)
            {
                res.Message = "ĐÃ CHẶN AN TOÀN: CH341A mặc định xuất mức áp 3.3V có thể làm hỏng chip hub SPD5118 (1.0V–1.8V) trên DDR5!\r\nNếu bạn ĐÃ lắp mạch chuyển/hạ áp DDR5 I2C 1.8V, hãy tick ô xác nhận adapter DDR5 trước khi đọc.";
                return res;
            }

            string err;
            if (!EnsureCh341Loaded(out err))
            {
                res.Message = err;
                return res;
            }

            lock (_ch341Lock)
            {
                IntPtr h = _fnOpen(devIdx);
                if (h == IntPtr.Zero || h.ToInt64() == -1L)
                {
                    res.Message = "Không mở được CH341A USB #" + devIdx + ".";
                    return res;
                }
                bool switchedPage = false;
                try
                {
                    _fnSetStream(devIdx, 1); // 100 kHz
                    int targetLen = byteLen >= 1024 ? 1024 : (byteLen <= 256 ? 256 : 512);
                    byte[] data = new byte[targetLen];
                    byte wAddr = (byte)(addr7Bit << 1);
                    byte rAddr = (byte)(wAddr | 1);

                    if (targetLen == 1024)
                    {
                        // DDR5 SPD5118: MR11 (reg 0x0B) selects page 0..7, read 128B window at 0x80..0xFF
                        switchedPage = true;
                        for (int page = 0; page < 8; page++)
                        {
                            if (!_fnStreamI2C(devIdx, 3, new byte[] { wAddr, 0x0B, (byte)page }, 0, null))
                                throw new IOException("Lỗi chọn page MR11=" + page);
                            Thread.Sleep(2);
                            byte[] pageBuf = ReadCh341Window(devIdx, wAddr, rAddr, 0x80, 128);
                            Array.Copy(pageBuf, 0, data, page * 128, 128);
                        }
                    }
                    else
                    {
                        if (targetLen >= 512)
                        {
                            switchedPage = true;
                            _fnStreamI2C(devIdx, 2, new byte[] { 0x6C, 0x00 }, 0, null); // SPA0 (0x36)
                            Thread.Sleep(2);
                        }
                        byte[] p0 = ReadCh341Window(devIdx, wAddr, rAddr, 0x00, 256);
                        Array.Copy(p0, 0, data, 0, 256);

                        if (targetLen >= 512)
                        {
                            _fnStreamI2C(devIdx, 2, new byte[] { 0x6E, 0x00 }, 0, null); // SPA1 (0x37)
                            Thread.Sleep(2);
                            byte[] p1 = ReadCh341Window(devIdx, wAddr, rAddr, 0x00, 256);
                            Array.Copy(p1, 0, data, 256, 256);
                        }
                    }

                    res.Success = true;
                    res.Data = data;
                    res.BackupPath = SaveTimestampedBackup(data, string.Format("CH341_0x{0:X2}", addr7Bit));
                    res.Message = string.Format("CH341A đọc thành công {0} byte tại 0x{1:X2}.\r\nĐã tự động lưu backup: {2}",
                        data.Length, addr7Bit, res.BackupPath);
                    return res;
                }
                catch (Exception ex)
                {
                    res.Message = "Lỗi đọc CH341A I2C: " + ex.Message;
                    return res;
                }
                finally
                {
                    if (switchedPage)
                    {
                        try
                        {
                            if (byteLen >= 1024)
                                _fnStreamI2C(devIdx, 3, new byte[] { (byte)(addr7Bit << 1), 0x0B, 0x00 }, 0, null);
                            else
                                _fnStreamI2C(devIdx, 2, new byte[] { 0x6C, 0x00 }, 0, null);
                        }
                        catch { }
                    }
                    _fnClose(devIdx);
                }
            }
        }

        private static byte[] ReadCh341Window(uint devIdx, byte wAddr, byte rAddr, int startReg, int count)
        {
            byte[] buf = new byte[count];
            for (int off = 0; off < count; off += 16)
            {
                int chunk = Math.Min(16, count - off);
                byte[] rx = new byte[chunk];
                if (!_fnStreamI2C(devIdx, 2, new byte[] { wAddr, (byte)(startReg + off) }, 0, null))
                    throw new IOException("Lỗi đặt con trỏ EEPROM tại 0x" + (startReg + off).ToString("X2"));
                if (!_fnStreamI2C(devIdx, 1, new byte[] { rAddr }, (uint)chunk, rx))
                    throw new IOException("Lỗi đọc EEPROM tại 0x" + (startReg + off).ToString("X2"));
                Array.Copy(rx, 0, buf, off, chunk);
            }
            return buf;
        }

        private static SpdBridgeResult WriteSpdCh341(uint devIdx, byte addr7Bit, byte[] data, bool allowDdr5WithAdapter, Action<string> log)
        {
            var res = new SpdBridgeResult();
            if (data.Length > 512 && !allowDdr5WithAdapter)
            {
                res.Message = "ĐÃ CHẶN AN TOÀN: Không ghi trực tiếp DDR5 1024B bằng CH341A khi chưa có adapter hạ áp 1.8V.";
                return res;
            }
            if (data.Length > 512)
            {
                res.Message = "Nạp ghi đè DDR5 SPD5118 yêu cầu mạch Arduino SPD-Reader-Writer hoặc RT809H để quản lý chính xác từng block MR11 & khóa bảo vệ vùng PMIC.";
                return res;
            }

            // Always read & backup existing EEPROM before touching any byte
            var preRead = ReadSpdCh341(devIdx, addr7Bit, data.Length, allowDdr5WithAdapter);
            if (preRead.Success) res.BackupPath = preRead.BackupPath;

            string err;
            if (!EnsureCh341Loaded(out err))
            {
                res.Message = err;
                return res;
            }

            lock (_ch341Lock)
            {
                IntPtr h = _fnOpen(devIdx);
                if (h == IntPtr.Zero || h.ToInt64() == -1L)
                {
                    res.Message = "Không mở được CH341A USB #" + devIdx + ".";
                    return res;
                }
                try
                {
                    _fnSetStream(devIdx, 1); // 100 kHz
                    byte wAddr = (byte)(addr7Bit << 1);
                    int len = Math.Min(512, data.Length);
                    if (len > 256)
                    {
                        _fnStreamI2C(devIdx, 2, new byte[] { 0x6C, 0x00 }, 0, null); // SPA0
                        Thread.Sleep(2);
                    }

                    for (int off = 0; off < len; off += 8)
                    {
                        if (off == 256)
                        {
                            _fnStreamI2C(devIdx, 2, new byte[] { 0x6E, 0x00 }, 0, null); // SPA1
                            Thread.Sleep(2);
                        }
                        int chunk = Math.Min(8, len - off);
                        byte[] pkt = new byte[2 + chunk];
                        pkt[0] = wAddr;
                        pkt[1] = (byte)(off & 0xFF);
                        Array.Copy(data, off, pkt, 2, chunk);
                        if (!_fnStreamI2C(devIdx, (uint)pkt.Length, pkt, 0, null))
                            throw new IOException("Lỗi ghi CH341A tại offset 0x" + off.ToString("X3"));
                        Thread.Sleep(12); // EEPROM page write cycle tWR
                        if (log != null && (off % 128 == 0))
                            log(string.Format("CH341A đang nạp {0}/{1} byte...", off + chunk, len));
                    }
                }
                catch (Exception ex)
                {
                    res.Message = "Lỗi ghi CH341A: " + ex.Message;
                    return res;
                }
                finally
                {
                    try { _fnStreamI2C(devIdx, 2, new byte[] { 0x6C, 0x00 }, 0, null); } catch { }
                    _fnClose(devIdx);
                }
            }

            // Full Read-Back Verify
            var verify = ReadSpdCh341(devIdx, addr7Bit, data.Length, allowDdr5WithAdapter);
            if (!verify.Success || verify.Data == null)
            {
                res.Message = "Đã ghi nhưng lỗi khi đọc lại xác minh.";
                return res;
            }

            var diffs = SpdAnalyzer.DiffSpdBytes(data, verify.Data);
            if (diffs.Count == 0)
            {
                res.Success = true;
                res.Data = verify.Data;
                res.Message = string.Format("✓ CH341A NẠP & XÁC MINH KHỚP 100% ({0} byte) tại 0x{1:X2}!", data.Length, addr7Bit);
                return res;
            }

            res.IsRswpLocked = true;
            res.Message = string.Format("⚠ Còn lệch {0}/{1} byte (thường do chip EE1004 đang bật khóa ghi RSWP hoặc kẹp lỏng chân WP/SDA). Với thanh bị khóa RSWP, cần mạch Arduino SPD-Reader-Writer (xung VHV 9V) hoặc RT809H.",
                diffs.Count, data.Length);
            return res;
        }

        private static string SaveTimestampedBackup(byte[] data, string prefix)
        {
            try
            {
                Directory.CreateDirectory(BackupDir);
                string path = Path.Combine(BackupDir, string.Format("{0}_{1:yyyyMMdd_HHmmss}.bin", prefix, DateTime.Now));
                File.WriteAllBytes(path, data);
                return path;
            }
            catch { return ""; }
        }

        private static bool RunSpdRwCli(string arguments, int timeoutMs, out string output, out int exitCode)
        {
            output = "";
            exitCode = -1;
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = SpdRwCliPath,
                    Arguments = arguments,
                    WorkingDirectory = SpdRwToolsDir,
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
                        output = "Hết thời gian chờ spdrwcli (" + timeoutMs + "ms).";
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
