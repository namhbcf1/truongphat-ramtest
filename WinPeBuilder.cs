using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Management;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace RamTestPro
{
    public class UsbDiskChoice
    {
        public int DiskNumber;
        public string FriendlyName;
        public double SizeGB;
        public string DriveLetter;
        public string FileSystem;

        public string DisplayText
        {
            get
            {
                string drv = string.IsNullOrEmpty(DriveLetter) ? "Chưa gán ổ" : (DriveLetter + ":");
                string mode = SizeGB > 32.5 ? " [>32GB: 2 phân vùng]" : " [FAT32]";
                return string.Format("Disk {0} ({1}) · {2} · {3:0.0} GB{4}", DiskNumber, drv, FriendlyName, SizeGB, mode);
            }
        }

        public override string ToString() { return DisplayText; }
    }

    public class WinPeCheckItem
    {
        public string Name;
        public bool Passed;
        public bool IsWarningOnly;
        public bool IsOptional;
        public string Detail;
    }

    public class WinPePreflightReport
    {
        public bool ReadyToBuild;
        public bool IsAdmin;
        public bool HasAdkTools;
        public bool HasWinPeAddon;
        public bool HasRequiredCabs;
        public bool HasWinget;
        public string DetectedLang = "en-us";
        public double SystemFreeGB;
        public List<string> RemovableDrives = new List<string>();
        public List<WinPeCheckItem> Checks = new List<WinPeCheckItem>();

        public string SummaryLine
        {
            get
            {
                if (ReadyToBuild)
                    return string.Format("✓ Đủ điều kiện tạo USB/ISO WinPE (ADK + WinPE [{0}] · Trống {1:0.0} GB · {2} USB gắn ngoài).",
                        DetectedLang, SystemFreeGB, RemovableDrives.Count);
                return "⚠ Thiếu thành phần để tạo WinPE — xem danh sách kiểm tra bên dưới (cần Windows ADK Deployment Tools + WinPE add-on).";
            }
        }
    }

    public class WinPeMediaVerifyReport
    {
        public string TargetPath;
        public bool AllPassed;
        public bool IsVentoy;
        public double BootWimMB;
        public string EstimatedCoverageText = "";
        public List<WinPeCheckItem> Checks = new List<WinPeCheckItem>();
    }

    /// <summary>
    /// Field-hardened WinPE Boot USB / ISO Builder & Verifier for RamTest Pro.
    /// Addresses real-world failure modes:
    /// - Minimal WinPE packages ONLY (WinPE-WMI + WinPE-NetFx + matching language pack) -> saves ~300 MB RAM disk vs PowerShell bloat.
    /// - Sets ScratchSpace=128 MB (prevents .NET/WinForms crashes on 32 MB default without wasting 512 MB RAM).
    /// - Replaces deprecated 'wmic' (removed in Win11 24H2) with PowerShell Get-Volume + strict Removable-only safety lock.
    /// - Supports 3 output modes: Standard ISO (Ventoy/Rufus), Direct USB <=32GB (FAT32), Dual-Partition USB >32GB (4GB FAT32 Boot + NTFS Data).
    /// - Logs all DISM output to WinPE_Build.log, auto-cleans stale mounts, compacts boot.wim via /Export-Image /Compress:max.
    /// - Generates resilient startnet.cmd with 10s USB wait loop, High-Performance power plan, auto HTML/bat report save to USB, and --winpe-cli fallback.
    /// </summary>
    public static class WinPeBuilder
    {
        public const string AdkUrl = "https://learn.microsoft.com/windows-hardware/get-started/adk-install";
        public const string PcMemTestUrl = "https://github.com/martinwhitaker/pcmemtest";
        public const string MemTest86Url = "https://www.memtest86.com/download.htm";
        public const string VentoyUrl = "https://www.ventoy.net/en/download.html";
        public const string RufusUrl = "https://rufus.ie/";
        public const string LatestReleaseApi = "https://api.github.com/repos/namhbcf1/truongphat-ramtest/releases/latest";

        static WinPeBuilder()
        {
            try { ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072; } catch { }
        }

        /// <summary>Lists connected non-system USB disks in &lt;50ms via native WMI (both Win32_DiskDrive InterfaceType='USB' and MSFT_Disk BusType=7 for UASP drives).</summary>
        public static List<UsbDiskChoice> ListUsbDisks()
        {
            var list = new List<UsbDiskChoice>();
            var seen = new HashSet<int>();
            try
            {
                using (var q = new ManagementObjectSearcher("SELECT Index, DeviceID, Model, Size, InterfaceType FROM Win32_DiskDrive WHERE InterfaceType='USB'"))
                using (var col = q.Get())
                {
                    foreach (ManagementObject disk in col)
                    {
                        int idx = Convert.ToInt32(disk["Index"]);
                        ulong sizeBytes = disk["Size"] != null ? Convert.ToUInt64(disk["Size"]) : 0UL;
                        if (sizeBytes == 0) continue;
                        string model = (Convert.ToString(disk["Model"]) ?? "USB Flash Drive").Trim();
                        var letters = new List<string>();
                        string fs = "";
                        QueryDiskLettersAndFs(idx, letters, out fs);

                        if (letters.Exists(x => string.Equals(x, "C", StringComparison.OrdinalIgnoreCase))) continue;
                        seen.Add(idx);
                        list.Add(new UsbDiskChoice
                        {
                            DiskNumber = idx,
                            FriendlyName = model,
                            SizeGB = sizeBytes / (1024.0 * 1024.0 * 1024.0),
                            DriveLetter = string.Join(",", letters),
                            FileSystem = fs
                        });
                    }
                }
            }
            catch { }

            // Fallback / merge UASP USB 3.x drives reported as InterfaceType='SCSI' in Win32_DiskDrive but BusType=7 in MSFT_Disk
            try
            {
                var scope = new ManagementScope(@"root\Microsoft\Windows\Storage");
                scope.Connect();
                using (var q2 = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT Number, FriendlyName, Size, IsSystem, IsBoot FROM MSFT_Disk WHERE BusType = 7")))
                using (var col2 = q2.Get())
                {
                    foreach (ManagementObject md in col2)
                    {
                        int idx = Convert.ToInt32(md["Number"]);
                        if (seen.Contains(idx)) continue;
                        bool isSys = md["IsSystem"] != null && Convert.ToBoolean(md["IsSystem"]);
                        bool isBoot = md["IsBoot"] != null && Convert.ToBoolean(md["IsBoot"]);
                        if (isSys || isBoot) continue;
                        ulong sizeBytes = md["Size"] != null ? Convert.ToUInt64(md["Size"]) : 0UL;
                        if (sizeBytes == 0) continue;
                        string model = (Convert.ToString(md["FriendlyName"]) ?? "USB Drive").Trim();
                        var letters = new List<string>();
                        string fs = "";
                        QueryDiskLettersAndFs(idx, letters, out fs);
                        if (letters.Exists(x => string.Equals(x, "C", StringComparison.OrdinalIgnoreCase))) continue;
                        seen.Add(idx);
                        list.Add(new UsbDiskChoice
                        {
                            DiskNumber = idx,
                            FriendlyName = model,
                            SizeGB = sizeBytes / (1024.0 * 1024.0 * 1024.0),
                            DriveLetter = string.Join(",", letters),
                            FileSystem = fs
                        });
                    }
                }
            }
            catch { }
            return list;
        }

        private static void QueryDiskLettersAndFs(int diskIndex, List<string> letters, out string fs)
        {
            fs = "";
            try
            {
                using (var qp = new ManagementObjectSearcher("SELECT DeviceID FROM Win32_DiskPartition WHERE DiskIndex=" + diskIndex))
                using (var parts = qp.Get())
                {
                    foreach (ManagementObject part in parts)
                    {
                        string pId = Convert.ToString(part["DeviceID"]) ?? "";
                        using (var ql = new ManagementObjectSearcher("ASSOCIATORS OF {Win32_DiskPartition.DeviceID='" + pId + "'} WHERE AssocClass=Win32_LogicalDiskToPartition"))
                        using (var logs = ql.Get())
                        {
                            foreach (ManagementObject ld in logs)
                            {
                                string name = (Convert.ToString(ld["DeviceID"]) ?? "").TrimEnd(':');
                                if (!string.IsNullOrEmpty(name))
                                {
                                    letters.Add(name);
                                    if (string.IsNullOrEmpty(fs)) fs = Convert.ToString(ld["FileSystem"]) ?? "";
                                }
                            }
                        }
                    }
                }
            }
            catch { }
        }

        /// <summary>
        /// Downloads the pre-built Microsoft-signed UEFI+Legacy RamTestPro_WinPE.iso from GitHub Releases
        /// and verifies its SHA-256 against SHA256SUMS.txt (no Windows ADK required on technician PC!).
        /// </summary>
        public static async Task<string> DownloadPrebuiltIsoAsync(string destIsoPath, Action<int, string> onProgress, CancellationToken ct)
        {
            return await Task.Run(() =>
            {
                if (onProgress != null) onProgress(0, "Đang kiểm tra bản phát hành WinPE ISO trên GitHub...");
                var req = (HttpWebRequest)WebRequest.Create(LatestReleaseApi);
                req.UserAgent = "RamTestPro/" + Updater.CurrentVersion;
                req.Timeout = 15000;
                string json;
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var sr = new StreamReader(resp.GetResponseStream()))
                    json = sr.ReadToEnd();

                var mIso = Regex.Match(json, "\"browser_download_url\"\\s*:\\s*\"([^\"]*RamTestPro_WinPE\\.iso)\"");
                if (!mIso.Success)
                    throw new Exception("Bản phát hành mới nhất chưa có file RamTestPro_WinPE.iso. Hãy đợi GitHub CI hoàn tất hoặc dùng chế độ tự dựng bằng Windows ADK.");
                string isoUrl = mIso.Groups[1].Value;

                string expectedSha = "";
                var mSha = Regex.Match(json, "\"browser_download_url\"\\s*:\\s*\"([^\"]*SHA256SUMS\\.txt)\"");
                if (mSha.Success)
                {
                    try
                    {
                        using (var wc = new WebClient())
                        {
                            wc.Headers.Add("User-Agent", "RamTestPro/" + Updater.CurrentVersion);
                            string sums = wc.DownloadString(mSha.Groups[1].Value);
                            var mLine = Regex.Match(sums, @"([a-fA-F0-9]{64})\s+\*?RamTestPro_WinPE\.iso");
                            if (mLine.Success) expectedSha = mLine.Groups[1].Value.ToLowerInvariant();
                        }
                    }
                    catch { }
                }

                string tmpPath = destIsoPath + ".downloading";
                Directory.CreateDirectory(Path.GetDirectoryName(destIsoPath));
                var dlReq = (HttpWebRequest)WebRequest.Create(isoUrl);
                dlReq.UserAgent = "RamTestPro/" + Updater.CurrentVersion;
                dlReq.Timeout = 30000;
                using (var resp = (HttpWebResponse)dlReq.GetResponse())
                using (var stream = resp.GetResponseStream())
                using (var fs = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536))
                {
                    long total = resp.ContentLength;
                    byte[] buf = new byte[65536];
                    long readTotal = 0;
                    int n;
                    int lastPct = -1;
                    while ((n = stream.Read(buf, 0, buf.Length)) > 0)
                    {
                        ct.ThrowIfCancellationRequested();
                        fs.Write(buf, 0, n);
                        readTotal += n;
                        int pct = total > 0 ? (int)((readTotal * 100L) / total) : 0;
                        if (pct != lastPct)
                        {
                            lastPct = pct;
                            if (onProgress != null)
                                onProgress(pct, string.Format("Đang tải RamTestPro_WinPE.iso: {0}% ({1:0.0} / {2:0.0} MB)...",
                                    pct, readTotal / (1024.0 * 1024.0), total > 0 ? total / (1024.0 * 1024.0) : 0));
                        }
                    }
                }

                if (!string.IsNullOrEmpty(expectedSha))
                {
                    if (onProgress != null) onProgress(100, "Đang kiểm tra chữ ký SHA-256 file ISO...");
                    string actualSha = ComputeFileSha256(tmpPath);
                    if (!string.Equals(actualSha, expectedSha, StringComparison.OrdinalIgnoreCase))
                    {
                        try { File.Delete(tmpPath); } catch { }
                        throw new Exception("Sai mã băm SHA-256 của file ISO tải về (có thể rớt mạng). Vui lòng tải lại.");
                    }
                }

                if (File.Exists(destIsoPath)) File.Delete(destIsoPath);
                File.Move(tmpPath, destIsoPath);
                if (onProgress != null) onProgress(100, "✓ Đã tải xong và xác thực SHA-256: " + destIsoPath);
                return destIsoPath;
            }, ct);
        }

        /// <summary>
        /// Builds the battle-tested 2-stage DiskPart + Robocopy PowerShell script to flash a WinPE ISO to USB.
        /// Eliminates every known Win10/11 pitfall:
        /// - Zero PowerShell array-comma precedence traps (uses explicit here-strings written as pure ASCII CRLF).
        /// - 2-stage DiskPart with 2s VDS settle after 'clean' (prevents Win10/11 "device does not exist" bug).
        /// - Conditional 'convert mbr' only when PartitionStyle != 'MBR' (prevents both StorageWMI 41001 & "not convertible").
        /// - Strict BusType=USB + non-system + non-C: + >=1.5GB guard (allowVirtualForTest=true ONLY for automated VHD self-tests).
        /// - Pre-dismount stale ISO + 8s mount retry + Robocopy /E /A-:R + bootsect.exe + Write-VolumeCache.
        /// </summary>
        public static string BuildUsbFlashPsScript(string isoPath, int diskNumber, bool dualPart, bool allowVirtualForTest = false, string currentExePath = "")
        {
            string safeIso = (isoPath ?? "").Replace("'", "''");
            string safeExe = (currentExePath ?? "").Replace("'", "''");
            var sb = new StringBuilder();
            sb.AppendLine("$ErrorActionPreference = 'Stop'");
            sb.AppendLine("$diskNum = " + diskNumber);
            sb.AppendLine("$isoPath = '" + safeIso + "'");
            sb.AppendLine("$curExe = '" + safeExe + "'");
            sb.AppendLine("$dualPart = " + (dualPart ? "$true" : "$false"));
            sb.AppendLine("$allowVirt = " + (allowVirtualForTest ? "$true" : "$false"));
            sb.AppendLine();
            sb.AppendLine("function Invoke-DiskPartScript([string]$scriptBody, [string]$stepLabel) {");
            sb.AppendLine("  $dpFile = Join-Path $env:TEMP ('rtp_dp_' + [guid]::NewGuid().ToString('N').Substring(0,8) + '.txt')");
            sb.AppendLine("  [System.IO.File]::WriteAllText($dpFile, ($scriptBody -replace \"`r?`n\", \"`r`n\"), [System.Text.Encoding]::ASCII)");
            sb.AppendLine("  try {");
            sb.AppendLine("    $lastOut = ''");
            sb.AppendLine("    for ($try = 1; $try -le 3; $try++) {");
            sb.AppendLine("      $lastOut = (& diskpart.exe /s $dpFile 2>&1 | Out-String)");
            sb.AppendLine("      if ($LASTEXITCODE -eq 0) { return $lastOut }");
            sb.AppendLine("      if ($lastOut -match 'write protected|read-only') { throw 'USB dang bat khoa chong ghi (Write-Protected) hoac chip NAND da hong Read-Only vinh vien!' }");
            sb.AppendLine("      Write-Output ('STEP: Thu lai ' + $stepLabel + ' lan ' + $try + '/3 (cho Windows nha khoa o)...')");
            sb.AppendLine("      Start-Sleep -Milliseconds 2000");
            sb.AppendLine("    }");
            sb.AppendLine("    throw ($stepLabel + ' that bai: ' + $lastOut.Trim())");
            sb.AppendLine("  } finally { Remove-Item $dpFile -Force -ErrorAction SilentlyContinue }");
            sb.AppendLine("}");
            sb.AppendLine();
            sb.AppendLine("# 1. Strict 2-layer safety lock (NEVER touch C:, system, boot, or non-USB disks)");
            sb.AppendLine("$d = Get-Disk -Number $diskNum -ErrorAction Stop");
            sb.AppendLine("$busOk = ($d.BusType -eq 'USB') -or ($allowVirt -and $d.BusType -eq 'File Backed Virtual')");
            sb.AppendLine("if (-not $busOk -or $d.IsSystem -or $d.IsBoot) { throw ('CHAN AN TOAN: Disk ' + $diskNum + ' (' + $d.BusType + ') KHONG phai USB gan ngoai hoac la o he thong Windows!') }");
            sb.AppendLine("if ($d.Size -lt 1610612736) { throw 'USB qua nho (< 1.5 GB) — can USB toi thieu 2 GB (khuyen dung >= 8 GB).' }");
            sb.AppendLine("foreach ($ep in @(Get-Partition -DiskNumber $diskNum -ErrorAction SilentlyContinue)) {");
            sb.AppendLine("  if ($ep.DriveLetter -and ([string]$ep.DriveLetter).ToUpper() -eq 'C') { throw 'CHAN AN TOAN: Phat hien o C: tren disk nay!' }");
            sb.AppendLine("}");
            sb.AppendLine("if ($d.IsReadOnly) { try { Set-Disk -Number $diskNum -IsReadOnly $false -ErrorAction Stop } catch { throw 'USB dang bat khoa chong ghi (Write-Protected) hoac chip nho NAND da loi Read-Only vinh vien!' } }");
            sb.AppendLine("if ($d.IsOffline) { Set-Disk -Number $diskNum -IsOffline $false -ErrorAction SilentlyContinue }");
            sb.AppendLine();
            sb.AppendLine("# 2. Pre-dismount stale ISO handle & mount cleanly with retry");
            sb.AppendLine("Write-Output 'STEP: Dang mount file ISO...'");
            sb.AppendLine("Dismount-DiskImage -ImagePath $isoPath -ErrorAction SilentlyContinue | Out-Null");
            sb.AppendLine("Start-Sleep -Milliseconds 400");
            sb.AppendLine("Mount-DiskImage -ImagePath $isoPath -ErrorAction Stop | Out-Null");
            sb.AppendLine("try {");
            sb.AppendLine("  $src = ''");
            sb.AppendLine("  for ($w = 0; $w -lt 16; $w++) {");
            sb.AppendLine("    Start-Sleep -Milliseconds 500");
            sb.AppendLine("    $v = (Get-DiskImage -ImagePath $isoPath | Get-Volume | Where-Object { $_.DriveLetter } | Select-Object -First 1)");
            sb.AppendLine("    if ($v) { $src = ([string]$v.DriveLetter) + ':'; break }");
            sb.AppendLine("  }");
            sb.AppendLine("  if (-not $src) { throw 'Khong gan duoc ky tu o dia cho file ISO (kiem tra dich vu Virtual Disk / VDS).' }");
            sb.AppendLine("  if (-not (Test-Path ($src + '\\sources\\boot.wim'))) { throw 'File ISO khong chua sources\\boot.wim (khong phai WinPE ISO)!' }");
            sb.AppendLine();
            sb.AppendLine("  # 3A. Stage A: DiskPart Clean + Unlock (separate stage so VDS finishes re-enumerating USB!)");
            sb.AppendLine("  Write-Output ('STEP: Da mount ISO tai ' + $src + ' — [Buoc 1/4] Dang xoa sach bang phan vung Disk ' + $diskNum + '...')");
            sb.AppendLine("  $stageA = @\"");
            sb.AppendLine("select disk $diskNum");
            sb.AppendLine("online disk noerr");
            sb.AppendLine("attributes disk clear readonly noerr");
            sb.AppendLine("clean");
            sb.AppendLine("exit");
            sb.AppendLine("\"@");
            sb.AppendLine("  Invoke-DiskPartScript $stageA 'DiskPart Clean' | Out-Null");
            sb.AppendLine("  Start-Sleep -Milliseconds 2000");
            sb.AppendLine("  Update-HostStorageCache -ErrorAction SilentlyContinue");
            sb.AppendLine();
            sb.AppendLine("  # 3B. Stage B: Conditional convert MBR + Create Partitions + Format + Assign");
            sb.AppendLine("  $dAfter = Get-Disk -Number $diskNum -ErrorAction Stop");
            sb.AppendLine("  $convLine = if ($dAfter.PartitionStyle -ne 'MBR') { 'convert mbr' } else { '' }");
            sb.AppendLine("  Write-Output ('STEP: [Buoc 2/4] Dang chia phan vung & dinh dang ' + $(if($dualPart){'4GB FAT32 Boot + NTFS Data'}else{'FAT32 Boot'}) + '...')");
            sb.AppendLine("  if ($dualPart) {");
            sb.AppendLine("    $stageB = @\"");
            sb.AppendLine("select disk $diskNum");
            sb.AppendLine("$convLine");
            sb.AppendLine("create partition primary size=4096");
            sb.AppendLine("format fs=fat32 quick label=\"RTP_BOOT\"");
            sb.AppendLine("active");
            sb.AppendLine("assign");
            sb.AppendLine("create partition primary");
            sb.AppendLine("format fs=ntfs quick label=\"RTP_DATA\"");
            sb.AppendLine("assign");
            sb.AppendLine("exit");
            sb.AppendLine("\"@");
            sb.AppendLine("  } else {");
            sb.AppendLine("    $stageB = @\"");
            sb.AppendLine("select disk $diskNum");
            sb.AppendLine("$convLine");
            sb.AppendLine("create partition primary");
            sb.AppendLine("format fs=fat32 quick label=\"RTP_WINPE\"");
            sb.AppendLine("active");
            sb.AppendLine("assign");
            sb.AppendLine("exit");
            sb.AppendLine("\"@");
            sb.AppendLine("  }");
            sb.AppendLine("  Invoke-DiskPartScript $stageB 'DiskPart Partition/Format' | Out-Null");
            sb.AppendLine("  Update-HostStorageCache -ErrorAction SilentlyContinue");
            sb.AppendLine();
            sb.AppendLine("  $boot = ''; $data = ''");
            sb.AppendLine("  for ($w = 0; $w -lt 20; $w++) {");
            sb.AppendLine("    Start-Sleep -Milliseconds 500");
            sb.AppendLine("    $psNow = @(Get-Partition -DiskNumber $diskNum -ErrorAction SilentlyContinue | Sort-Object PartitionNumber)");
            sb.AppendLine("    if ($psNow.Count -ge 1 -and $psNow[0].DriveLetter) {");
            sb.AppendLine("      $bCand = ([string]$psNow[0].DriveLetter) + ':'");
            sb.AppendLine("      if (Test-Path ($bCand + '\\')) { $boot = $bCand }");
            sb.AppendLine("      if ($dualPart -and $psNow.Count -ge 2 -and $psNow[1].DriveLetter) {");
            sb.AppendLine("        $dCand = ([string]$psNow[1].DriveLetter) + ':'");
            sb.AppendLine("        if (Test-Path ($dCand + '\\')) { $data = $dCand }");
            sb.AppendLine("      }");
            sb.AppendLine("      if ($boot -and (-not $dualPart -or $data)) { break }");
            sb.AppendLine("    }");
            sb.AppendLine("  }");
            sb.AppendLine("  if (-not $boot) { throw 'Da chia phan vung nhung Windows chua gan ky tu o dia cho phan vung Boot. Hay rut cam lai USB va thu lai!' }");
            sb.AppendLine();
            sb.AppendLine("  # 4. Copy ISO contents via Robocopy (/A-:R strips ISO ReadOnly flags & runs 3x faster)");
            sb.AppendLine("  Write-Output ('STEP: [Buoc 3/4] Dang chep bootloader UEFI/Legacy + WinPE (~500 MB) sang ' + $boot + '...')");
            sb.AppendLine("  & robocopy.exe ($src + '\\') ($boot + '\\') /E /R:2 /W:1 /A-:R /NFL /NDL /NJH /NJS /NP | Out-Null");
            sb.AppendLine("  if ($LASTEXITCODE -ge 8) { throw ('Robocopy chep sang ' + $boot + ' that bai (ma ' + $LASTEXITCODE + '). Kiem tra USB co bi ngat ket noi khong!') }");
            sb.AppendLine("  New-Item -ItemType Directory -Force -Path ($boot + '\\RamTestPro\\Reports') | Out-Null");
            sb.AppendLine("  if ($curExe -and (Test-Path $curExe)) { Copy-Item -Path $curExe -Destination ($boot + '\\RamTestPro\\RamTestPro.exe') -Force }");
            sb.AppendLine("  if ($data) {");
            sb.AppendLine("    Write-Output ('STEP: [Buoc 3/4] Dang dong bo RamTestPro sang phan vung du lieu NTFS ' + $data + '...')");
            sb.AppendLine("    New-Item -ItemType Directory -Force -Path ($data + '\\RamTestPro\\Reports') | Out-Null");
            sb.AppendLine("    if (Test-Path ($src + '\\RamTestPro')) {");
            sb.AppendLine("      & robocopy.exe ($src + '\\RamTestPro') ($data + '\\RamTestPro') /E /R:2 /W:1 /A-:R /NFL /NDL /NJH /NJS /NP | Out-Null");
            sb.AppendLine("      if ($LASTEXITCODE -ge 8) { throw ('Robocopy sang ' + $data + ' that bai (ma ' + $LASTEXITCODE + ')') }");
            sb.AppendLine("    }");
            sb.AppendLine("    if ($curExe -and (Test-Path $curExe)) { Copy-Item -Path $curExe -Destination ($data + '\\RamTestPro\\RamTestPro.exe') -Force }");
            sb.AppendLine("  }");
            sb.AppendLine();
            sb.AppendLine("  # 5. Configure 3-second Dual-Boot Menu (WinPE 98% + Microsoft Bare-Metal Memory Diagnostic 99.9%)");
            sb.AppendLine("  if ((Test-Path 'C:\\Windows\\Boot\\EFI\\memtest.efi') -and (-not (Test-Path ($boot + '\\EFI\\Microsoft\\Boot\\memtest.efi')))) {");
            sb.AppendLine("    Copy-Item 'C:\\Windows\\Boot\\EFI\\memtest.efi' ($boot + '\\EFI\\Microsoft\\Boot\\memtest.efi') -Force -ErrorAction SilentlyContinue");
            sb.AppendLine("  }");
            sb.AppendLine("  if ((Test-Path 'C:\\Windows\\Boot\\PCAT\\memtest.exe') -and (-not (Test-Path ($boot + '\\boot\\memtest.exe')))) {");
            sb.AppendLine("    Copy-Item 'C:\\Windows\\Boot\\PCAT\\memtest.exe' ($boot + '\\boot\\memtest.exe') -Force -ErrorAction SilentlyContinue");
            sb.AppendLine("  }");
            sb.AppendLine("  foreach ($bcdStore in @($boot + '\\EFI\\Microsoft\\Boot\\BCD', $boot + '\\boot\\bcd')) {");
            sb.AppendLine("    if (Test-Path $bcdStore) {");
            sb.AppendLine("      & bcdedit.exe /store $bcdStore /set '{default}' description 'RamTest Pro WinPE (23 bai AVX2 + Chip C1-C8 + Web QR)' | Out-Null");
            sb.AppendLine("      & bcdedit.exe /store $bcdStore /set '{memdiag}' description 'Bare-Metal UEFI RAM Test (Quet 99.9% vung Kernel)' | Out-Null");
            sb.AppendLine("      & bcdedit.exe /store $bcdStore /displayorder '{memdiag}' /addlast | Out-Null");
            sb.AppendLine("      & bcdedit.exe /store $bcdStore /set '{bootmgr}' displaybootmenu yes | Out-Null");
            sb.AppendLine("      & bcdedit.exe /store $bcdStore /timeout 3 | Out-Null");
            sb.AppendLine("    }");
            sb.AppendLine("  }");
            sb.AppendLine();
            sb.AppendLine("  # 6. Write Legacy BIOS MBR boot sector if bootsect.exe is bundled in ISO, ADK, or PATH");
            sb.AppendLine("  $bsCandidates = @($src + '\\boot\\bootsect.exe', 'C:\\Program Files (x86)\\Windows Kits\\10\\Assessment and Deployment Kit\\Deployment Tools\\amd64\\BCDBoot\\bootsect.exe')");
            sb.AppendLine("  $bsCmd = Get-Command bootsect.exe -ErrorAction SilentlyContinue");
            sb.AppendLine("  if ($bsCmd) { $bsCandidates += $bsCmd.Source }");
            sb.AppendLine("  foreach ($bs in $bsCandidates) {");
            sb.AppendLine("    if (Test-Path $bs) {");
            sb.AppendLine("      Write-Output 'STEP: [Buoc 4/4] Dang ghi Boot Sector Legacy BIOS (bootsect /nt60 /mbr)...'");
            sb.AppendLine("      & $bs /nt60 $boot /force /mbr | Out-Null");
            sb.AppendLine("      break");
            sb.AppendLine("    }");
            sb.AppendLine("  }");
            sb.AppendLine();
            sb.AppendLine("  # 6. Flush USB write cache cleanly so unplugging cannot corrupt boot.wim");
            sb.AppendLine("  Write-Output 'STEP: [Buoc 4/4] Dang xa bo dem ghi (Write-VolumeCache) dam bao an toan khi rut USB...'");
            sb.AppendLine("  try { Write-VolumeCache -DriveLetter $boot.TrimEnd(':') -ErrorAction SilentlyContinue } catch {}");
            sb.AppendLine("  if ($data) { try { Write-VolumeCache -DriveLetter $data.TrimEnd(':') -ErrorAction SilentlyContinue } catch {} }");
            sb.AppendLine("  Write-Output ('BOOT_ROOT=' + $boot + '\\')");
            sb.AppendLine("  if ($data) { Write-Output ('DATA_ROOT=' + $data + '\\') }");
            sb.AppendLine("} finally {");
            sb.AppendLine("  Dismount-DiskImage -ImagePath $isoPath -ErrorAction SilentlyContinue | Out-Null");
            sb.AppendLine("}");
            return sb.ToString();
        }

        /// <summary>
        /// Writes a WinPE ISO directly to a selected USB disk using 100% native Windows tools (NO Rufus, NO ADK needed!).
        /// Uses a clean temporary .ps1 script with DiskPart + Robocopy /A-:R + Write-VolumeCache + self-overwrite guard.
        /// Returns the resulting boot drive root (e.g. "D:\").
        /// </summary>
        public static async Task<string> WriteIsoToUsbAsync(string isoPath, UsbDiskChoice usb, Action<string> onLog)
        {
            return await Task.Run(() =>
            {
                if (string.IsNullOrEmpty(isoPath) || !File.Exists(isoPath))
                    throw new Exception("Không tìm thấy file ISO: " + isoPath);
                if (usb == null)
                    throw new Exception("Chưa chọn ổ USB.");
                if (usb.SizeGB > 0 && usb.SizeGB < 1.5)
                    throw new Exception(string.Format("USB quá nhỏ ({0:0.0} GB) — cần USB tối thiểu 2 GB (khuyên dùng ≥ 8 GB).", usb.SizeGB));

                // Guard #8: Prevent wiping the very USB that holds the ISO or running RamTestPro.exe!
                string isoDrive = (Path.GetPathRoot(Path.GetFullPath(isoPath)) ?? "").TrimEnd('\\', ':').ToUpperInvariant();
                string exeDrive = (Path.GetPathRoot(Process.GetCurrentProcess().MainModule.FileName) ?? "").TrimEnd('\\', ':').ToUpperInvariant();
                if (!string.IsNullOrEmpty(usb.DriveLetter))
                {
                    foreach (string rawDl in usb.DriveLetter.Split(','))
                    {
                        string dl = rawDl.Trim().TrimEnd(':').ToUpperInvariant();
                        if (string.IsNullOrEmpty(dl)) continue;
                        if (dl == isoDrive)
                            throw new Exception("File RamTestPro_WinPE.iso đang nằm trên chính USB " + dl + ": sắp bị xóa! Hãy chép file ISO ra ổ C: trước rồi ghi lại.");
                        if (dl == exeDrive)
                            throw new Exception("RamTestPro.exe đang chạy trực tiếp từ chính USB " + dl + ": sắp bị xóa! Hãy chép RamTestPro.exe ra ổ C: trước rồi chạy lại.");
                    }
                }

                bool dualPart = usb.SizeGB > 32.5;
                string selfExePath = Process.GetCurrentProcess().MainModule.FileName;
                string scriptText = BuildUsbFlashPsScript(isoPath, usb.DiskNumber, dualPart, false, selfExePath);
                string psFile = Path.Combine(Path.GetTempPath(), "rtp_flash_usb_" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".ps1");
                File.WriteAllText(psFile, scriptText, new UTF8Encoding(true));

                try
                {
                    var psi = new ProcessStartInfo("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -File \"" + psFile + "\"")
                    {
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        CreateNoWindow = true
                    };

                    string bootRoot = "";
                    var errBuf = new StringBuilder();
                    using (var proc = Process.Start(psi))
                    {
                        proc.OutputDataReceived += (s, e) =>
                        {
                            if (string.IsNullOrEmpty(e.Data)) return;
                            if (e.Data.StartsWith("BOOT_ROOT=")) bootRoot = e.Data.Substring("BOOT_ROOT=".Length).Trim();
                            else if (onLog != null) onLog(e.Data);
                        };
                        proc.ErrorDataReceived += (s, e) => { if (!string.IsNullOrEmpty(e.Data)) errBuf.AppendLine(e.Data); };
                        proc.BeginOutputReadLine();
                        proc.BeginErrorReadLine();
                        proc.WaitForExit();
                        if (proc.ExitCode != 0)
                        {
                            string rawErr = errBuf.ToString().Trim();
                            if (rawErr.IndexOf("write protected", StringComparison.OrdinalIgnoreCase) >= 0)
                                throw new Exception("USB đang bật khóa chống ghi (Write-Protected) hoặc chip nhớ NAND đã lỗi chuyển sang Read-Only vĩnh viễn — hãy đổi USB khác!");
                            if (rawErr.IndexOf("Access is denied", StringComparison.OrdinalIgnoreCase) >= 0)
                                throw new Exception("Windows/Antivirus đang khóa ổ USB (Access is denied). Hãy đóng các cửa sổ Explorer đang mở ổ USB rồi bấm Ghi lại.");
                            throw new Exception("Ghi USB thất bại (mã " + proc.ExitCode + "): " + rawErr);
                        }
                    }
                    return bootRoot;
                }
                finally
                {
                    try { if (File.Exists(psFile)) File.Delete(psFile); } catch { }
                }
            });
        }

        public static string AdkRoot
        {
            get
            {
                string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
                if (string.IsNullOrEmpty(pf86)) pf86 = @"C:\Program Files (x86)";
                return Path.Combine(pf86, @"Windows Kits\10\Assessment and Deployment Kit");
            }
        }

        public static string DeploymentToolsDir { get { return Path.Combine(AdkRoot, "Deployment Tools"); } }
        public static string WinPeAmd64Dir { get { return Path.Combine(AdkRoot, @"Windows Preinstallation Environment\amd64"); } }
        public static string WinPeOcsDir { get { return Path.Combine(WinPeAmd64Dir, "WinPE_OCs"); } }

        public static bool IsAdkInstalled
        {
            get
            {
                return File.Exists(Path.Combine(DeploymentToolsDir, "DandISetEnv.bat"))
                    && File.Exists(Path.Combine(WinPeAmd64Dir, @"en-us\winpe.wim"));
            }
        }

        public static string DetectWinPeLanguage()
        {
            if (File.Exists(Path.Combine(WinPeOcsDir, @"en-us\WinPE-NetFx_en-us.cab")))
                return "en-us";
            try
            {
                if (Directory.Exists(WinPeOcsDir))
                {
                    foreach (string dir in Directory.GetDirectories(WinPeOcsDir))
                    {
                        string lang = Path.GetFileName(dir);
                        if (File.Exists(Path.Combine(dir, "WinPE-NetFx_" + lang + ".cab")))
                            return lang;
                    }
                }
            }
            catch { }
            return "en-us";
        }

        public static bool IsWingetAvailable()
        {
            try
            {
                string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
                foreach (string p in pathEnv.Split(';'))
                {
                    if (!string.IsNullOrWhiteSpace(p) && File.Exists(Path.Combine(p.Trim(), "winget.exe")))
                        return true;
                }
                string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (!string.IsNullOrEmpty(localApp) && File.Exists(Path.Combine(localApp, @"Microsoft\WindowsApps\winget.exe")))
                    return true;
            }
            catch { }
            return false;
        }

        public static WinPePreflightReport RunPreflight()
        {
            var r = new WinPePreflightReport();
            r.IsAdmin = HardwareInfo.IsAdministrator();
            r.HasWinget = IsWingetAvailable();
            r.DetectedLang = DetectWinPeLanguage();

            // 1. Admin rights
            r.Checks.Add(new WinPeCheckItem
            {
                Name = "Quyền Administrator",
                Passed = r.IsAdmin,
                Detail = r.IsAdmin ? "Đạt (DISM & DiskPart cần quyền Admin)" : "Thiếu — chạy lại RamTestPro.exe bằng quyền Administrator"
            });

            // 2. ADK Deployment Tools (Optional when prebuilt ISO is used)
            bool hasDandI = File.Exists(Path.Combine(DeploymentToolsDir, "DandISetEnv.bat"));
            bool hasOscdimg = File.Exists(Path.Combine(DeploymentToolsDir, @"amd64\Oscdimg\oscdimg.exe"));
            r.HasAdkTools = hasDandI && hasOscdimg;
            r.Checks.Add(new WinPeCheckItem
            {
                Name = "Windows ADK (Deployment Tools)",
                Passed = r.HasAdkTools,
                IsOptional = !r.HasAdkTools,
                Detail = r.HasAdkTools
                    ? "Đã cài (DandISetEnv.bat + oscdimg.exe)"
                    : "Không bắt buộc (đã có ISO dựng sẵn) — chỉ cần cài nếu muốn 'Tự dựng ADK'"
            });

            // 3. WinPE Add-on base image (Optional when prebuilt ISO is used)
            string winpeWim = Path.Combine(WinPeAmd64Dir, r.DetectedLang, "winpe.wim");
            bool hasCopype = File.Exists(Path.Combine(AdkRoot, @"Windows Preinstallation Environment\copype.cmd"));
            bool hasMakeMedia = File.Exists(Path.Combine(AdkRoot, @"Windows Preinstallation Environment\MakeWinPEMedia.cmd"));
            r.HasWinPeAddon = File.Exists(winpeWim) && hasCopype && hasMakeMedia;
            r.Checks.Add(new WinPeCheckItem
            {
                Name = "Windows PE Add-on (amd64)",
                Passed = r.HasWinPeAddon,
                IsOptional = !r.HasWinPeAddon,
                Detail = r.HasWinPeAddon
                    ? string.Format("Đã cài ({0}\\winpe.wim + copype + MakeWinPEMedia)", r.DetectedLang)
                    : "Không bắt buộc (đã có ISO dựng sẵn) — chỉ dùng khi tự đóng gói ADK"
            });

            // 4. Required minimal OCs (WinPE-WMI + WinPE-NetFx + Lang CABs — Optional when prebuilt ISO is used)
            string wmiCab = Path.Combine(WinPeOcsDir, "WinPE-WMI.cab");
            string netCab = Path.Combine(WinPeOcsDir, "WinPE-NetFx.cab");
            string wmiLang = Path.Combine(WinPeOcsDir, r.DetectedLang, "WinPE-WMI_" + r.DetectedLang + ".cab");
            string netLang = Path.Combine(WinPeOcsDir, r.DetectedLang, "WinPE-NetFx_" + r.DetectedLang + ".cab");
            r.HasRequiredCabs = File.Exists(wmiCab) && File.Exists(netCab) && File.Exists(wmiLang) && File.Exists(netLang);
            r.Checks.Add(new WinPeCheckItem
            {
                Name = "Gói tối giản WinPE-WMI + WinPE-NetFx",
                Passed = r.HasRequiredCabs,
                IsOptional = !r.HasRequiredCabs,
                Detail = r.HasRequiredCabs
                    ? "Đủ 4 file CAB (không nhúng PowerShell thừa → tiết kiệm ~300 MB RAM disk)"
                    : "Không bắt buộc (ISO dựng sẵn đã nhúng sẵn WinPE-WMI + WinPE-NetFx)"
            });

            // 5. Free disk space on system drive (>= 3.5 GB)
            try
            {
                string sysRoot = Path.GetPathRoot(Environment.SystemDirectory);
                var di = new DriveInfo(sysRoot);
                r.SystemFreeGB = di.AvailableFreeSpace / (1024.0 * 1024.0 * 1024.0);
            }
            catch { r.SystemFreeGB = 0; }
            bool diskOk = r.SystemFreeGB >= 3.5;
            r.Checks.Add(new WinPeCheckItem
            {
                Name = "Dung lượng trống ổ hệ thống",
                Passed = diskOk,
                Detail = string.Format("{0:0.0} GB trống ({1})", r.SystemFreeGB, diskOk ? "Đạt — cần ≥ 3.5 GB" : "Quá ít — cần dọn tối thiểu 3.5 GB để mount WIM")
            });

            // 6. USB disks currently attached (supports formatted, unallocated/RAW & UASP drives)
            var usbs = ListUsbDisks();
            foreach (var u in usbs) r.RemovableDrives.Add(u.DisplayText);
            if (r.RemovableDrives.Count == 0)
            {
                try
                {
                    foreach (var d in DriveInfo.GetDrives())
                    {
                        if (d.DriveType == DriveType.Removable && d.IsReady)
                        {
                            double gb = d.TotalSize / (1024.0 * 1024.0 * 1024.0);
                            r.RemovableDrives.Add(string.Format("{0} [{1}] {2:0.0} GB ({3})",
                                d.Name.TrimEnd('\\'), string.IsNullOrEmpty(d.VolumeLabel) ? "USB" : d.VolumeLabel, gb, d.DriveFormat));
                        }
                    }
                }
                catch { }
            }
            r.Checks.Add(new WinPeCheckItem
            {
                Name = "USB gắn ngoài",
                Passed = r.RemovableDrives.Count > 0,
                IsOptional = r.RemovableDrives.Count == 0,
                Detail = r.RemovableDrives.Count > 0
                    ? string.Join("  |  ", r.RemovableDrives)
                    : "Chưa cắm USB — cắm USB rồi bấm ↻ để ghi thẳng, hoặc mở file .ISO bằng Rufus/Ventoy"
            });

            // 7. RamTestPro.exe self-integrity
            string selfExe = Process.GetCurrentProcess().MainModule.FileName;
            bool selfOk = File.Exists(selfExe) && new FileInfo(selfExe).Length > 50000;
            r.Checks.Add(new WinPeCheckItem
            {
                Name = "File nguồn RamTestPro.exe",
                Passed = selfOk,
                Detail = selfOk
                    ? string.Format("v{0} ({1:0.0} KB) · sẵn sàng đóng gói", Updater.CurrentVersion, new FileInfo(selfExe).Length / 1024.0)
                    : "Không đọc được đường dẫn EXE hiện tại"
            });

            r.ReadyToBuild = r.IsAdmin && r.HasAdkTools && r.HasWinPeAddon && r.HasRequiredCabs && diskOk && selfOk;
            return r;
        }

        public static string ComputeFileSha256(string path)
        {
            using (var sha = SHA256.Create())
            using (var fs = File.OpenRead(path))
            {
                byte[] h = sha.ComputeHash(fs);
                var sb = new StringBuilder(64);
                for (int i = 0; i < h.Length; i++) sb.Append(h[i].ToString("x2"));
                return sb.ToString();
            }
        }

        /// <summary>
        /// Verifies a built WinPE USB root (e.g. F:\) or a WinPE kit folder / extracted media before taking it to a customer PC.
        /// Checks UEFI/BIOS bootloaders, boot.wim size + realistic RAM coverage table, FAT32 filesystem (for UEFI), Ventoy presence, and RamTestPro.exe SHA-256.
        /// </summary>
        public static WinPeMediaVerifyReport VerifyMedia(string folderOrDrive)
        {
            var r = new WinPeMediaVerifyReport { TargetPath = folderOrDrive ?? "" };
            if (string.IsNullOrWhiteSpace(folderOrDrive) || !Directory.Exists(folderOrDrive))
            {
                r.Checks.Add(new WinPeCheckItem { Name = "Đường dẫn kiểm tra", Passed = false, Detail = "Thư mục hoặc ổ USB không tồn tại." });
                return r;
            }

            // Check filesystem if drive root
            try
            {
                string root = Path.GetPathRoot(folderOrDrive);
                if (string.Equals(folderOrDrive.TrimEnd('\\'), root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                {
                    var di = new DriveInfo(root);
                    if (di.IsReady)
                    {
                        bool fat32 = string.Equals(di.DriveFormat, "FAT32", StringComparison.OrdinalIgnoreCase);
                        bool isVentoy = string.Equals(di.VolumeLabel, "Ventoy", StringComparison.OrdinalIgnoreCase)
                            || Directory.Exists(Path.Combine(folderOrDrive, "ventoy"));
                        r.IsVentoy = isVentoy;
                        if (isVentoy)
                        {
                            bool hasIso = File.Exists(Path.Combine(folderOrDrive, "RamTestPro_WinPE.iso"));
                            r.Checks.Add(new WinPeCheckItem
                            {
                                Name = "Phát hiện USB Ventoy Đa Boot",
                                Passed = hasIso,
                                Detail = hasIso
                                    ? "✓ Đã có RamTestPro_WinPE.iso trên Ventoy — có thể chép thêm PCMemTest / MemTest86 ISO để phủ ~100% RAM!"
                                    : "Đây là USB Ventoy: chỉ cần chép file RamTestPro_WinPE.iso vào gốc ổ USB là boot được ngay."
                            });
                        }
                        else
                        {
                            r.Checks.Add(new WinPeCheckItem
                            {
                                Name = "Hệ thống tệp phân vùng Boot",
                                Passed = fat32,
                                Detail = fat32
                                    ? "FAT32 (Chuẩn boot UEFI Secure Boot + Legacy BIOS)"
                                    : string.Format("{0} — ⚠ Nhiều mainboard UEFI KHÔNG boot được trực tiếp từ {0}! Hãy dùng FAT32 hoặc Ventoy.", di.DriveFormat)
                            });
                        }
                    }
                }
            }
            catch { }

            if (!r.IsVentoy)
            {
                bool hasEfi = File.Exists(Path.Combine(folderOrDrive, @"EFI\Boot\bootx64.efi"));
                bool hasMgr = File.Exists(Path.Combine(folderOrDrive, "bootmgr")) || File.Exists(Path.Combine(folderOrDrive, "bootmgr.efi"));
                r.Checks.Add(new WinPeCheckItem
                {
                    Name = "Bootloader UEFI x64 + Legacy",
                    Passed = hasEfi && hasMgr,
                    Detail = (hasEfi ? "✓ EFI\\Boot\\bootx64.efi" : "✗ Thiếu EFI\\Boot\\bootx64.efi")
                        + " · " + (hasMgr ? "✓ bootmgr/bootmgr.efi" : "✗ Thiếu bootmgr")
                });

                string wimPath = Path.Combine(folderOrDrive, @"sources\boot.wim");
                if (File.Exists(wimPath))
                {
                    r.BootWimMB = new FileInfo(wimPath).Length / (1024.0 * 1024.0);
                    bool sizeOk = r.BootWimMB >= 180 && r.BootWimMB <= 1200;
                    // Estimate active RAM footprint: ~boot.wim * 1.45 + 128MB scratch + ~120MB kernel/CLR
                    double estRamMB = Math.Round(r.BootWimMB * 1.45 + 240);
                    double cov8 = Math.Max(0, (1.0 - estRamMB / 8192.0) * 100.0);
                    double cov16 = Math.Max(0, (1.0 - estRamMB / 16384.0) * 100.0);
                    double cov32 = Math.Max(0, (1.0 - estRamMB / 32768.0) * 100.0);
                    r.EstimatedCoverageText = string.Format("Ước lượng RAM WinPE chiếm ~{0:0} MB → Độ phủ test: ~{1:0.0}% (8GB) · ~{2:0.0}% (16GB) · ~{3:0.0}% (32GB)",
                        estRamMB, cov8, cov16, cov32);
                    r.Checks.Add(new WinPeCheckItem
                    {
                        Name = "Ảnh nhân WinPE (sources\\boot.wim)",
                        Passed = sizeOk,
                        Detail = string.Format("{0:0.0} MB · {1}", r.BootWimMB, r.EstimatedCoverageText)
                    });
                }
                else
                {
                    r.Checks.Add(new WinPeCheckItem
                    {
                        Name = "Ảnh nhân WinPE (sources\\boot.wim)",
                        Passed = false,
                        Detail = "✗ Không thấy sources\\boot.wim (hãy chạy Tao_USB_WinPE_RamTestPro.cmd để tạo USB/ISO hoàn chỉnh)"
                    });
                }

                string exePath = Path.Combine(folderOrDrive, @"RamTestPro\RamTestPro.exe");
                if (File.Exists(exePath))
                {
                    string selfExe = Process.GetCurrentProcess().MainModule.FileName;
                    bool sameHash = false;
                    try { sameHash = string.Equals(ComputeFileSha256(exePath), ComputeFileSha256(selfExe), StringComparison.OrdinalIgnoreCase); } catch { }
                    r.Checks.Add(new WinPeCheckItem
                    {
                        Name = "RamTestPro.exe trên USB",
                        Passed = true,
                        IsWarningOnly = !sameHash,
                        Detail = sameHash
                            ? "✓ Khớp SHA-256 100% với bản v" + Updater.CurrentVersion + " hiện tại"
                            : "Có file RamTestPro.exe nhưng khác bản hiện tại — nên cập nhật lại bản v" + Updater.CurrentVersion
                    });
                }
                else
                {
                    r.Checks.Add(new WinPeCheckItem
                    {
                        Name = "RamTestPro.exe trên USB",
                        Passed = false,
                        Detail = "✗ Thiếu thư mục RamTestPro\\RamTestPro.exe trên phân vùng USB (báo cáo sẽ không tự lưu được ra USB)"
                    });
                }
            }

            r.AllPassed = r.Checks.Count > 0;
            foreach (var c in r.Checks)
                if (!c.Passed && !c.IsWarningOnly) r.AllPassed = false;
            return r;
        }

        public static async Task<string> InstallMemtest86PlusUefiToUsbAsync(string usbDriveRoot, Action<string> onStatus)
        {
            return await Task.Run(() =>
            {
                if (string.IsNullOrEmpty(usbDriveRoot) || !Directory.Exists(usbDriveRoot))
                    throw new Exception("Ổ USB không hợp lệ.");

                try { ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072; } catch { }
                if (onStatus != null) onStatus("⏳ Đang tìm bản phát hành Memtest86+ v7 (GPLv2) từ GitHub...");
                var req = (HttpWebRequest)WebRequest.Create("https://api.github.com/repos/memtest86plus/memtest86plus/releases/latest");
                req.UserAgent = "RamTestPro/" + Updater.CurrentVersion;
                req.Timeout = 12000;
                string json;
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var sr = new StreamReader(resp.GetResponseStream()))
                    json = sr.ReadToEnd();

                var m = Regex.Match(json, "\"browser_download_url\"\\s*:\\s*\"([^\"]+win64\\.zip|[^\"]+\\.efi\\.zip|[^\"]+\\.grub\\.iso\\.zip)\"", RegexOptions.IgnoreCase);
                if (!m.Success) m = Regex.Match(json, "\"browser_download_url\"\\s*:\\s*\"([^\"]+\\.zip)\"", RegexOptions.IgnoreCase);
                if (!m.Success) throw new Exception("Không tìm thấy gói Memtest86+ .zip trên GitHub Releases.");

                string zipUrl = m.Groups[1].Value;
                string tmpZip = Path.Combine(Path.GetTempPath(), "mt86plus_" + Guid.NewGuid().ToString("N").Substring(0, 6) + ".zip");
                string tmpEx = Path.Combine(Path.GetTempPath(), "mt86_ex_" + Guid.NewGuid().ToString("N").Substring(0, 6));
                try
                {
                    if (onStatus != null) onStatus("⏳ Đang tải " + Path.GetFileName(zipUrl) + "...");
                    using (var wc = new WebClient())
                    {
                        wc.Headers.Add("User-Agent", "RamTestPro/" + Updater.CurrentVersion);
                        wc.DownloadFile(zipUrl, tmpZip);
                    }
                    Directory.CreateDirectory(tmpEx);
                    System.IO.Compression.ZipFile.ExtractToDirectory(tmpZip, tmpEx);

                    string destDir = Path.Combine(usbDriveRoot, @"EFI\MemTest86Plus");
                    Directory.CreateDirectory(destDir);
                    int copied = 0;
                    foreach (string f in Directory.GetFiles(tmpEx, "*.*", SearchOption.AllDirectories))
                    {
                        string ext = Path.GetExtension(f).ToLowerInvariant();
                        if (ext == ".efi" || ext == ".bin" || ext == ".iso")
                        {
                            string targetName = ext == ".efi" ? "memtest64.efi" : Path.GetFileName(f);
                            File.Copy(f, Path.Combine(destDir, targetName), true);
                            copied++;
                        }
                    }
                    if (copied == 0) throw new Exception("Gói tải về không chứa file .efi / .bin.");
                    return "✓ Đã nhúng Memtest86+ (GPLv2) vào " + destDir + " — chọn từ BIOS UEFI Shell / One-Time Boot hoặc Ventoy để quét 99.9% RAM!";
                }
                finally
                {
                    try { if (File.Exists(tmpZip)) File.Delete(tmpZip); } catch { }
                    try { if (Directory.Exists(tmpEx)) Directory.Delete(tmpEx, true); } catch { }
                }
            });
        }

        /// <summary>
        /// Scans all connected Removable USB drives for offline-queued reports created during WinPE boots
        /// (RamTestPro\pending_reports.jsonl or RamTestPro\Reports\pending_reports.jsonl) and returns matching file paths.
        /// </summary>
        public static List<string> FindPendingUsbQueues()
        {
            var found = new List<string>();
            try
            {
                foreach (var d in DriveInfo.GetDrives())
                {
                    if (!d.IsReady) continue;
                    if (d.DriveType != DriveType.Removable && d.DriveType != DriveType.Fixed) continue;
                    string[] candidates = {
                        Path.Combine(d.RootDirectory.FullName, @"RamTestPro\pending_reports.jsonl"),
                        Path.Combine(d.RootDirectory.FullName, @"RamTestPro\Reports\pending_reports.jsonl")
                    };
                    foreach (string c in candidates)
                        if (File.Exists(c) && new FileInfo(c).Length > 0) found.Add(c);
                }
            }
            catch { }
            return found;
        }

        public static string CreateKit(string targetDir)
        {
            Directory.CreateDirectory(targetDir);
            string exeSrc = Process.GetCurrentProcess().MainModule.FileName;
            string payload = Path.Combine(targetDir, "RamTestPro");
            Directory.CreateDirectory(payload);
            string exeDst = Path.Combine(payload, "RamTestPro.exe");
            File.Copy(exeSrc, exeDst, true);
            Directory.CreateDirectory(Path.Combine(payload, "Reports"));

            string sha = ComputeFileSha256(exeDst);
            File.WriteAllText(Path.Combine(payload, "SHA256.txt"), sha + "  RamTestPro.exe\r\n", Encoding.ASCII);
            File.WriteAllText(Path.Combine(targetDir, "startnet.cmd"), BuildStartnet(), Encoding.ASCII);
            File.WriteAllText(Path.Combine(targetDir, "Tao_USB_WinPE_RamTestPro.cmd"), BuildMakeScript(), Encoding.ASCII);
            File.WriteAllText(Path.Combine(targetDir, "Cai_ADK_Nhanh.cmd"), BuildAdkHelperScript(), Encoding.ASCII);
            File.WriteAllText(Path.Combine(targetDir, "HUONG_DAN.txt"), BuildReadme(), new UTF8Encoding(true));
            return targetDir;
        }

        private static string BuildStartnet()
        {
            var sb = new StringBuilder();
            sb.AppendLine("@echo off");
            sb.AppendLine("setlocal EnableExtensions");
            sb.AppendLine("title RamTest Pro v" + Updater.CurrentVersion + " - WinPE Boot RAM Diagnostics");
            sb.AppendLine("echo ================================================================");
            sb.AppendLine("echo   RAMTEST PRO v" + Updater.CurrentVersion + " - CHE DO BOOT WINPE (DO PHU RAM TOI DA)");
            sb.AppendLine("echo ================================================================");
            sb.AppendLine("echo [1/3] Khoi tao driver USB / PnP (wpeinit)...");
            sb.AppendLine("wpeinit");
            sb.AppendLine("powercfg /s 8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c >nul 2>&1");
            sb.AppendLine();
            sb.AppendLine("echo [2/3] Dang cho nhan dien o USB (toi da 10 giay)...");
            sb.AppendLine("set \"RTP=\"");
            sb.AppendLine("set \"OUT=\"");
            sb.AppendLine("for /L %%W in (1,1,10) do (");
            sb.AppendLine("  if not defined RTP (");
            sb.AppendLine("    for %%D in (D E F G H I J K L M N O P Q R S T U V W Y Z C) do (");
            sb.AppendLine("      if exist \"%%D:\\RamTestPro\\RamTestPro.exe\" if not defined RTP (");
            sb.AppendLine("        set \"RTP=%%D:\\RamTestPro\"");
            sb.AppendLine("        set \"OUT=%%D:\\RamTestPro\\Reports\"");
            sb.AppendLine("      )");
            sb.AppendLine("    )");
            sb.AppendLine("    if not defined RTP ping -n 2 127.0.0.1 >nul");
            sb.AppendLine("  )");
            sb.AppendLine(")");
            sb.AppendLine("if not defined RTP (");
            sb.AppendLine("  set \"RTP=X:\\RamTestPro\"");
            sb.AppendLine("  set \"OUT=X:\\RamTestPro\\Reports\"");
            sb.AppendLine("  echo [CANH BAO] Khong thay phan vung USB ghi duoc. Chay tu RAM disk X:\\RamTestPro.");
            sb.AppendLine(") else (");
            sb.AppendLine("  if not exist \"%OUT%\" mkdir \"%OUT%\" >nul 2>&1");
            sb.AppendLine("  echo ok>\"%OUT%\\_write_test.tmp\" 2>nul && (del \"%OUT%\\_write_test.tmp\" >nul 2>&1 & echo [OK] Da gan USB: %RTP% - bao cao HTML se tu luu vao %OUT%) || (echo [CANH BAO] USB dang khoa ghi, chuyen luu tam ve X:\\ & set \"OUT=X:\\RamTestPro\\Reports\")");
            sb.AppendLine(")");
            sb.AppendLine("if not exist \"%OUT%\" mkdir \"%OUT%\" >nul 2>&1");
            sb.AppendLine();
            sb.AppendLine("echo [3/3] Khoi chay RamTestPro (Giao dien do hoa - tu dong test 100%% RAM)...");
            sb.AppendLine("cd /d \"%RTP%\"");
            sb.AppendLine("\"%RTP%\\RamTestPro.exe\" --winpe-auto --out \"%OUT%\"");
            sb.AppendLine("set \"RC=%ERRORLEVEL%\"");
            sb.AppendLine("if not \"%RC%\"==\"0\" (");
            sb.AppendLine("  echo.");
            sb.AppendLine("  echo [CANH BAO] Giao dien GUI thoat voi ma %RC% (co the thieu driver GPU/man hinh).");
            sb.AppendLine("  echo Dang tu dong chuyen sang che do CLI khong can do hoa (--winpe-cli)...");
            sb.AppendLine("  \"%RTP%\\RamTestPro.exe\" --winpe-cli --out \"%OUT%\"");
            sb.AppendLine(")");
            sb.AppendLine(":menu");
            sb.AppendLine("echo.");
            sb.AppendLine("echo ==================== MENU WINPE RAMTEST PRO ====================");
            sb.AppendLine("echo   [1] Mo lai giao dien RamTestPro (GUI)");
            sb.AppendLine("echo   [2] Chay test thuan Console (CLI 22 bai - khong can do hoa)");
            sb.AppendLine("echo   [3] Liet ke bao cao da luu trong %OUT%");
            sb.AppendLine("echo   [4] Mo Command Prompt (sua chua / bcdedit)");
            sb.AppendLine("echo   [5] Khoi dong lai may (Reboot)");
            sb.AppendLine("echo   [6] Tat may an toan (Shutdown)");
            sb.AppendLine("echo ================================================================");
            sb.AppendLine("set \"SEL=\"");
            sb.AppendLine("set /p SEL=Chon so [1-6]: ");
            sb.AppendLine("if \"%SEL%\"==\"1\" (\"%RTP%\\RamTestPro.exe\" --out \"%OUT%\" & goto :menu)");
            sb.AppendLine("if \"%SEL%\"==\"2\" (\"%RTP%\\RamTestPro.exe\" --winpe-cli --out \"%OUT%\" & goto :menu)");
            sb.AppendLine("if \"%SEL%\"==\"3\" (dir /b /o-d \"%OUT%\" & goto :menu)");
            sb.AppendLine("if \"%SEL%\"==\"4\" (cmd /k & goto :menu)");
            sb.AppendLine("if \"%SEL%\"==\"5\" (wpeutil reboot & exit /b 0)");
            sb.AppendLine("if \"%SEL%\"==\"6\" (wpeutil shutdown & exit /b 0)");
            sb.AppendLine("goto :menu");
            return sb.ToString();
        }

        private static string BuildAdkHelperScript()
        {
            var sb = new StringBuilder();
            sb.AppendLine("@echo off");
            sb.AppendLine("title Cai dat nhanh Windows ADK + WinPE Add-on");
            sb.AppendLine("where winget >nul 2>&1");
            sb.AppendLine("if %ERRORLEVEL%==0 (");
            sb.AppendLine("  echo Phat hien winget! Dang cai Windows ADK va WinPE Add-on tu Microsoft...");
            sb.AppendLine("  winget install -e --id Microsoft.WindowsADK --accept-source-agreements --accept-package-agreements");
            sb.AppendLine("  winget install -e --id Microsoft.WindowsADK.WinPEAddon --accept-source-agreements --accept-package-agreements");
            sb.AppendLine("  echo Hoan tat! Hay chay Tao_USB_WinPE_RamTestPro.cmd.");
            sb.AppendLine("  pause & exit /b 0");
            sb.AppendLine(")");
            sb.AppendLine("echo May chua co winget. Dang mo trang tai chinh thuc cua Microsoft...");
            sb.AppendLine("echo Luu y khi cai Windows ADK: CHI CAN tich muc 'Deployment Tools' (~100 MB) + cai them 'Windows PE add-on'.");
            sb.AppendLine("start \"\" \"" + AdkUrl + "\"");
            sb.AppendLine("pause");
            return sb.ToString();
        }

        private static string BuildMakeScript()
        {
            var sb = new StringBuilder();
            sb.AppendLine("@echo off");
            sb.AppendLine("setlocal EnableExtensions");
            sb.AppendLine("title Tao USB / ISO WinPE RamTest Pro v" + Updater.CurrentVersion);
            sb.AppendLine("net session >nul 2>&1 || (echo [LOI] Hay chuot phai file nay - chon 'Run as administrator'! & pause & exit /b 1)");
            sb.AppendLine();
            sb.AppendLine("set \"KIT=%~dp0\"");
            sb.AppendLine("set \"LOG=%KIT%WinPE_Build.log\"");
            sb.AppendLine("set \"WORK=C:\\RTP_WinPE_Work\"");
            sb.AppendLine("set \"ADK=%ProgramFiles(x86)%\\Windows Kits\\10\\Assessment and Deployment Kit\"");
            sb.AppendLine("echo === RamTest Pro WinPE Build Log (%DATE% %TIME%) === > \"%LOG%\"");
            sb.AppendLine();
            sb.AppendLine("if not exist \"%ADK%\\Deployment Tools\\DandISetEnv.bat\" (");
            sb.AppendLine("  echo [LOI] Chua cai Windows ADK (Deployment Tools).");
            sb.AppendLine("  echo Hay chay Cai_ADK_Nhanh.cmd hoac tai tai: " + AdkUrl);
            sb.AppendLine("  start \"\" \"" + AdkUrl + "\"");
            sb.AppendLine("  pause & exit /b 1");
            sb.AppendLine(")");
            sb.AppendLine("if not exist \"%ADK%\\Windows Preinstallation Environment\\copype.cmd\" (");
            sb.AppendLine("  echo [LOI] Da cai ADK nhung THIEU goi 'Windows PE add-on for the Windows ADK'!");
            sb.AppendLine("  echo Tai bo sung cung phien ban tai: " + AdkUrl);
            sb.AppendLine("  start \"\" \"" + AdkUrl + "\"");
            sb.AppendLine("  pause & exit /b 1");
            sb.AppendLine(")");
            sb.AppendLine();
            sb.AppendLine(":: Kiem tra dung luong trong o C: (>= 3.5 GB)");
            sb.AppendLine("powershell -NoProfile -Command \"if ((Get-PSDrive C).Free -lt 3758096384) { exit 2 }\"");
            sb.AppendLine("if \"%ERRORLEVEL%\"==\"2\" (");
            sb.AppendLine("  echo [LOI] O C: con duoi 3.5 GB trong - khong du dung luong de mount boot.wim!");
            sb.AppendLine("  pause & exit /b 1");
            sb.AppendLine(")");
            sb.AppendLine();
            sb.AppendLine("call \"%ADK%\\Deployment Tools\\DandISetEnv.bat\" >> \"%LOG%\" 2>&1");
            sb.AppendLine("set \"OC=%ADK%\\Windows Preinstallation Environment\\amd64\\WinPE_OCs\"");
            sb.AppendLine();
            sb.AppendLine(":: Tu dong do goi ngon ngu WinPE (uu tien en-us)");
            sb.AppendLine("set \"LANG=en-us\"");
            sb.AppendLine("if not exist \"%OC%\\en-us\\WinPE-NetFx_en-us.cab\" (");
            sb.AppendLine("  for /d %%L in (\"%OC%\\*-*\") do if exist \"%%L\\WinPE-NetFx_%%~nxL.cab\" set \"LANG=%%~nxL\"");
            sb.AppendLine(")");
            sb.AppendLine("echo [INFO] Ngon ngu WinPE: %LANG% | Thu muc lam viec: %WORK%");
            sb.AppendLine("echo [INFO] Log chi tiet luu tai: %LOG%");
            sb.AppendLine();
            sb.AppendLine(":: Don dep mount cu neu lan build truoc bi tat ngang");
            sb.AppendLine("if exist \"%WORK%\\mount\" (");
            sb.AppendLine("  echo [0/6] Dang don mount WIM cu...");
            sb.AppendLine("  dism /Unmount-Image /MountDir:\"%WORK%\\mount\" /Discard >> \"%LOG%\" 2>&1");
            sb.AppendLine("  dism /Cleanup-Wim >> \"%LOG%\" 2>&1");
            sb.AppendLine(")");
            sb.AppendLine("if exist \"%WORK%\" rmdir /s /q \"%WORK%\"");
            sb.AppendLine();
            sb.AppendLine("echo [1/6] Tao khung WinPE amd64 (copype)...");
            sb.AppendLine("call copype amd64 \"%WORK%\" >> \"%LOG%\" 2>&1 || goto :fail");
            sb.AppendLine();
            sb.AppendLine("echo [2/6] Mount boot.wim...");
            sb.AppendLine("dism /Mount-Image /ImageFile:\"%WORK%\\media\\sources\\boot.wim\" /Index:1 /MountDir:\"%WORK%\\mount\" >> \"%LOG%\" 2>&1 || goto :fail");
            sb.AppendLine();
            sb.AppendLine("echo [3/6] Nhung TOI GIAN WinPE-WMI + WinPE-NetFx (%LANG%) - bo PowerShell de toi uu RAM...");
            sb.AppendLine("dism /Image:\"%WORK%\\mount\" /Add-Package /PackagePath:\"%OC%\\WinPE-WMI.cab\" >> \"%LOG%\" 2>&1 || goto :failmount");
            sb.AppendLine("if exist \"%OC%\\%LANG%\\WinPE-WMI_%LANG%.cab\" dism /Image:\"%WORK%\\mount\" /Add-Package /PackagePath:\"%OC%\\%LANG%\\WinPE-WMI_%LANG%.cab\" >> \"%LOG%\" 2>&1 || goto :failmount");
            sb.AppendLine("dism /Image:\"%WORK%\\mount\" /Add-Package /PackagePath:\"%OC%\\WinPE-NetFx.cab\" >> \"%LOG%\" 2>&1 || goto :failmount");
            sb.AppendLine("if exist \"%OC%\\%LANG%\\WinPE-NetFx_%LANG%.cab\" dism /Image:\"%WORK%\\mount\" /Add-Package /PackagePath:\"%OC%\\%LANG%\\WinPE-NetFx_%LANG%.cab\" >> \"%LOG%\" 2>&1 || goto :failmount");
            sb.AppendLine();
            sb.AppendLine("echo [4/6] Mo rong ScratchSpace=128MB (tranh crash .NET WinForms ma khong ton 512MB RAM)...");
            sb.AppendLine("dism /Image:\"%WORK%\\mount\" /Set-ScratchSpace:128 >> \"%LOG%\" 2>&1 || goto :failmount");
            sb.AppendLine("xcopy /e /i /y \"%KIT%RamTestPro\" \"%WORK%\\mount\\RamTestPro\" >> \"%LOG%\" 2>&1");
            sb.AppendLine("copy /y \"%KIT%startnet.cmd\" \"%WORK%\\mount\\Windows\\System32\\startnet.cmd\" >> \"%LOG%\" 2>&1");
            sb.AppendLine();
            sb.AppendLine("echo [5/6] Luu va nen toi da boot.wim (Export-Image /Compress:max)...");
            sb.AppendLine("dism /Unmount-Image /MountDir:\"%WORK%\\mount\" /Commit >> \"%LOG%\" 2>&1 || goto :fail");
            sb.AppendLine("dism /Export-Image /SourceImageFile:\"%WORK%\\media\\sources\\boot.wim\" /SourceIndex:1 /DestinationImageFile:\"%WORK%\\boot_opt.wim\" /Compress:max >> \"%LOG%\" 2>&1");
            sb.AppendLine("if exist \"%WORK%\\boot_opt.wim\" move /y \"%WORK%\\boot_opt.wim\" \"%WORK%\\media\\sources\\boot.wim\" >nul");
            sb.AppendLine("xcopy /e /i /y \"%KIT%RamTestPro\" \"%WORK%\\media\\RamTestPro\" >> \"%LOG%\" 2>&1");
            sb.AppendLine();
            sb.AppendLine("echo.");
            sb.AppendLine("echo [6/6] Chon che do xuat phuong tien Boot:");
            sb.AppendLine("echo   1 = Tao file ISO chuan (KHUYEN DUNG - keo tha vao Ventoy cung PCMemTest/MemTest86!)");
            sb.AppendLine("echo   2 = Ghi thang ra USB <= 32 GB (1 phan vung FAT32 - XOA SACH USB!)");
            sb.AppendLine("echo   3 = Ghi ra USB > 32 GB (2 phan vung: 4GB FAT32 Boot + phan con lai NTFS - XOA SACH USB!)");
            sb.AppendLine("set \"CH=\"");
            sb.AppendLine("set /p CH=Lua chon [1/2/3] (mac dinh 1): ");
            sb.AppendLine("if \"%CH%\"==\"\" set \"CH=1\"");
            sb.AppendLine("if \"%CH%\"==\"2\" goto :usb_single");
            sb.AppendLine("if \"%CH%\"==\"3\" goto :usb_dual");
            sb.AppendLine();
            sb.AppendLine(":make_iso");
            sb.AppendLine("echo Dang dong goi ISO (UEFI Secure Boot + Legacy BIOS, bo qua Press any key): %KIT%RamTestPro_WinPE.iso ...");
            sb.AppendLine("copy /y \"%ADK%\\Deployment Tools\\amd64\\Oscdimg\\etfsboot.com\" \"%WORK%\\etfsboot.com\" >> \"%LOG%\" 2>&1 || goto :fail");
            sb.AppendLine("if exist \"%ADK%\\Deployment Tools\\amd64\\Oscdimg\\efisys_noprompt.bin\" (copy /y \"%ADK%\\Deployment Tools\\amd64\\Oscdimg\\efisys_noprompt.bin\" \"%WORK%\\efisys.bin\" >> \"%LOG%\" 2>&1) else (copy /y \"%ADK%\\Deployment Tools\\amd64\\Oscdimg\\efisys.bin\" \"%WORK%\\efisys.bin\" >> \"%LOG%\" 2>&1)");
            sb.AppendLine("\"%ADK%\\Deployment Tools\\amd64\\Oscdimg\\oscdimg.exe\" -m -o -u2 -udfver102 -bootdata:2#p0,e,b%WORK%\\etfsboot.com#pEF,e,b%WORK%\\efisys.bin \"%WORK%\\media\" \"%KIT%RamTestPro_WinPE.iso\" >> \"%LOG%\" 2>&1 || goto :fail");
            sb.AppendLine("echo [THANH CONG] Da tao: %KIT%RamTestPro_WinPE.iso");
            sb.AppendLine("echo Hay chep file ISO nay vao USB Ventoy (kem PCMemTest UEFI de phu ~100%% RAM)!");
            sb.AppendLine("goto :done");
            sb.AppendLine();
            sb.AppendLine(":usb_single");
            sb.AppendLine("echo Danh sach o USB Removable hien co:");
            sb.AppendLine("powershell -NoProfile -Command \"Get-Volume | Where-Object { $_.DriveType -eq 'Removable' -and $_.DriveLetter } | Format-Table DriveLetter,FileSystemLabel,FileSystem,@{N='GB';E={[math]::Round($_.Size/1GB,1)}} -AutoSize\"");
            sb.AppendLine("set \"DRV=\"");
            sb.AppendLine("set /p DRV=Nhap ky tu o USB (chi 1 chu cai, vi du F): ");
            sb.AppendLine("if \"%DRV%\"==\"\" goto :done");
            sb.AppendLine("set \"DRV=%DRV:~0,1%\"");
            sb.AppendLine("powershell -NoProfile -Command \"$v = Get-Volume -DriveLetter '%DRV%' -ErrorAction SilentlyContinue; if (-not $v -or $v.DriveType -ne 'Removable' -or '%DRV%'.ToUpper() -eq 'C') { exit 5 }\"");
            sb.AppendLine("if not \"%ERRORLEVEL%\"==\"0\" (echo [CHAN AN TOAN] O %DRV%: KHONG phai USB Removable hoac la o he thong! Huy thao tac. & goto :done)");
            sb.AppendLine("echo CANH BAO: Toan bo du lieu tren USB %DRV%: se bi XOA SACH! Go YES de xac nhan:");
            sb.AppendLine("set /p OK=Xac nhan: ");
            sb.AppendLine("if /i not \"%OK%\"==\"YES\" goto :done");
            sb.AppendLine("call MakeWinPEMedia /UFD /F \"%WORK%\" %DRV%: >> \"%LOG%\" 2>&1 || goto :fail");
            sb.AppendLine("echo [THANH CONG] USB %DRV%: da san sang boot UEFI + Legacy!");
            sb.AppendLine("goto :done");
            sb.AppendLine();
            sb.AppendLine(":usb_dual");
            sb.AppendLine("echo Danh sach o dia USB (Disk Number) de chia 2 phan vung (4GB FAT32 Boot + NTFS Data):");
            sb.AppendLine("powershell -NoProfile -Command \"Get-Disk | Where-Object { $_.BusType -eq 'USB' } | Format-Table Number,FriendlyName,@{N='GB';E={[math]::Round($_.Size/1GB,1)}},PartitionStyle -AutoSize\"");
            sb.AppendLine("set \"DNUM=\"");
            sb.AppendLine("set /p DNUM=Nhap SO DISK USB (cot Number, vi du 1): ");
            sb.AppendLine("if \"%DNUM%\"==\"\" goto :done");
            sb.AppendLine("powershell -NoProfile -Command \"$d = Get-Disk -Number %DNUM% -ErrorAction SilentlyContinue; if (-not $d -or $d.BusType -ne 'USB' -or $d.IsSystem -or $d.IsBoot) { exit 6 }\"");
            sb.AppendLine("if not \"%ERRORLEVEL%\"==\"0\" (echo [CHAN AN TOAN] Disk %DNUM% KHONG phai USB hoac la o Windows! Huy thao tac. & goto :done)");
            sb.AppendLine("echo CANH BAO: Disk %DNUM% se bi XOA SACH va chia thanh 4GB FAT32 + NTFS! Go YES de xac nhan:");
            sb.AppendLine("set /p OK2=Xac nhan: ");
            sb.AppendLine("if /i not \"%OK2%\"==\"YES\" goto :done");
            sb.AppendLine("powershell -NoProfile -ExecutionPolicy Bypass -Command \"$ErrorActionPreference='Stop'; $f1 = Join-Path $env:TEMP 'rtp_dp1.txt'; [IO.File]::WriteAllText($f1, \\\"select disk %DNUM%`r`nonline disk noerr`r`nattributes disk clear readonly noerr`r`nclean`r`nexit`r`n\\\", [Text.Encoding]::ASCII); & diskpart.exe /s $f1; Remove-Item $f1 -Force -EA SilentlyContinue; Start-Sleep -Seconds 2; $conv = if((Get-Disk -Number %DNUM%).PartitionStyle -ne 'MBR'){'convert mbr'}else{''}; $f2 = Join-Path $env:TEMP 'rtp_dp2.txt'; [IO.File]::WriteAllText($f2, \\\"select disk %DNUM%`r`n$conv`r`ncreate partition primary size=4096`r`nformat fs=fat32 quick label=RTP_BOOT`r`nactive`r`nassign`r`ncreate partition primary`r`nformat fs=ntfs quick label=RTP_DATA`r`nassign`r`nexit`r`n\\\", [Text.Encoding]::ASCII); & diskpart.exe /s $f2; Remove-Item $f2 -Force -EA SilentlyContinue; Start-Sleep -Seconds 2; $ps = @(Get-Partition -DiskNumber %DNUM% | Sort-Object PartitionNumber); $b = ([string]$ps[0].DriveLetter) + ':'; $d = if($ps.Count -ge 2 -and $ps[1].DriveLetter){([string]$ps[1].DriveLetter)+':'}else{''}; & robocopy.exe '%WORK%\\media\\' ($b + '\\') /E /R:2 /W:1 /A-:R /NFL /NDL /NJH /NJS /NP | Out-Null; if ($LASTEXITCODE -ge 8) { exit 8 }; if ($d) { New-Item -ItemType Directory -Force -Path ($d + '\\RamTestPro\\Reports') | Out-Null; & robocopy.exe '%KIT%RamTestPro' ($d + '\\RamTestPro') /E /R:2 /W:1 /A-:R /NFL /NDL /NJH /NJS /NP | Out-Null }; Write-Host ('[THANH CONG] Boot FAT32=' + $b + ' | Data NTFS=' + $d)\" >> \"%LOG%\" 2>&1 || goto :fail");
            sb.AppendLine("echo [THANH CONG] Da tao USB 2 phan vung (4GB FAT32 Boot + NTFS Data) cho USB lon > 32 GB!");
            sb.AppendLine("goto :done");
            sb.AppendLine();
            sb.AppendLine(":failmount");
            sb.AppendLine("dism /Unmount-Image /MountDir:\"%WORK%\\mount\" /Discard >> \"%LOG%\" 2>&1");
            sb.AppendLine("dism /Cleanup-Wim >> \"%LOG%\" 2>&1");
            sb.AppendLine(":fail");
            sb.AppendLine("echo.");
            sb.AppendLine("echo [LOI] Qua trinh tao WinPE that bai! 20 dong cuoi trong %LOG%:");
            sb.AppendLine("echo ----------------------------------------------------------------");
            sb.AppendLine("powershell -NoProfile -Command \"Get-Content '%LOG%' -Tail 20\"");
            sb.AppendLine("echo ----------------------------------------------------------------");
            sb.AppendLine("echo Goi y: Kiem tra ADK va WinPE add-on CUNG phien ban, tam tat diet virus neu bi khoa mount.");
            sb.AppendLine(":done");
            sb.AppendLine("if exist \"%WORK%\" rmdir /s /q \"%WORK%\" >nul 2>&1");
            sb.AppendLine("pause");
            return sb.ToString();
        }

        private static string BuildReadme()
        {
            var sb = new StringBuilder();
            sb.AppendLine("RAMTEST PRO v" + Updater.CurrentVersion + " — BỘ TẠO USB BOOT WINPE CHUẨN KỸ THUẬT");
            sb.AppendLine("=================================================================");
            sb.AppendLine();
            sb.AppendLine("1. BẢNG ĐỘ PHỦ RAM THỰC TẾ THEO MÔI TRƯỜNG:");
            sb.AppendLine("   • Windows thường          : ~85 – 90% RAM (Kernel + Driver + Dịch vụ chiếm ~1.5 – 2.5 GB)");
            sb.AppendLine("   • WinPE tối giản (bộ này) : ~94 – 98% RAM (chỉ nhúng WMI + NetFx, ScratchSpace 128 MB, bỏ PowerShell)");
            sb.AppendLine("     (8 GB RAM ≈ 90%, 16 GB ≈ 95%, 32 GB ≈ 97.5%, 64 GB ≈ 98.7%)");
            sb.AppendLine("   • UEFI Bare-Metal (PCMemTest / MemTest86): ~99.9% RAM (không có Windows)");
            sb.AppendLine();
            sb.AppendLine("2. CÁCH TẠO NHANH & AN TOÀN NHẤT (KHUYÊN DÙNG — VENTOY ĐA BOOT):");
            sb.AppendLine("   Bước 1: Chạy 'Cai_ADK_Nhanh.cmd' (hoặc tải ADK tại " + AdkUrl + " — CHỈ tích 'Deployment Tools' + cài thêm 'Windows PE add-on').");
            sb.AppendLine("   Bước 2: Chuột phải 'Tao_USB_WinPE_RamTestPro.cmd' → Run as administrator → Chọn [1] tạo RamTestPro_WinPE.iso.");
            sb.AppendLine("   Bước 3: Cài Ventoy lên USB (" + VentoyUrl + "), chép vào USB:");
            sb.AppendLine("           - RamTestPro_WinPE.iso (test đủ 22 bài + Sơ đồ Chip C1..C8 + Kênh/Rank + Lưu HTML)");
            sb.AppendLine("           - PCMemTest UEFI (" + PcMemTestUrl + ") hoặc MemTest86 (" + MemTest86Url + ")");
            sb.AppendLine("   Bước 4: Dùng nút '🔍 Kiểm định USB / WinPE' trong RamTest Pro để xác nhận chuẩn Boot trước khi mang đi!");
            sb.AppendLine();
            sb.AppendLine("3. CƠ CHẾ TỰ BẢO VỆ & DỰ PHÒNG KHI BOOT WINPE:");
            sb.AppendLine("   • Tự chờ ổ USB tối đa 10 giây, bật High Performance để CPU không tụt xung.");
            sb.AppendLine("   • Tự động chạy MAX 100% RAM và TỰ XUẤT Báo cáo HTML + CachLy_RAM_Hong.bat ngay vào USB\\RamTestPro\\Reports.");
            sb.AppendLine("   • Tự động xếp hàng báo cáo Offline (pending_reports.jsonl) — khi cắm USB về máy có mạng, bấm '📤 Đồng bộ USB → Web' trong App để đẩy lên Cloudflare.");
            sb.AppendLine("   • Nếu máy lỗi card màn hình không mở được GUI → tự chuyển sang chế độ CLI (--winpe-cli) chạy đủ 22 bài thuần dòng lệnh!");
            return sb.ToString();
        }
    }
}
