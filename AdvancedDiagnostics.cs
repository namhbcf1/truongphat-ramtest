using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace RamTestPro
{
    public class AddressLineFaultResult
    {
        public bool Applicable;
        public bool IsSuspect;
        public int UniquePhysicalAddresses;
        public int SuspectBit = -1;
        public int MirrorPairCount;
        public int VaryingAddressBitCount;
        public string Severity = "ok"; // ok, warn, err
        public string Summary = "";
    }

    public static class AddressLineFaultDetector
    {
        private static int PopCount(ulong v)
        {
            int c = 0;
            while (v != 0) { v &= (v - 1UL); c++; }
            return c;
        }

        public static AddressLineFaultResult Analyze(IReadOnlyList<RamErrorRecord> errors)
        {
            var res = new AddressLineFaultResult();
            if (errors == null || errors.Count == 0) return res;

            var uniqSet = new HashSet<ulong>();
            var addrs = new List<ulong>();
            for (int i = 0; i < errors.Count && addrs.Count < 256; i++)
            {
                var e = errors[i];
                if (e != null && e.HasPhysicalAddress)
                {
                    ulong pa = e.PhysicalAddress & ~0x7UL;
                    if (uniqSet.Add(pa)) addrs.Add(pa);
                }
            }

            res.UniquePhysicalAddresses = addrs.Count;
            if (addrs.Count < 4)
            {
                res.Applicable = false;
                res.Summary = "Cần ít nhất 4 địa chỉ vật lý AWE khác nhau để phân tích bước nhảy đường địa chỉ (CA/RA/BA).";
                return res;
            }
            res.Applicable = true;

            int[] bitPairCounts = new int[40];
            ulong varyingMask = 0;
            ulong baseAddr = addrs[0];
            for (int i = 0; i < addrs.Count; i++)
            {
                varyingMask |= (addrs[i] ^ baseAddr);
                for (int j = i + 1; j < addrs.Count; j++)
                {
                    ulong d = addrs[i] ^ addrs[j];
                    if (d >= 8UL && (d & (d - 1UL)) == 0)
                    {
                        for (int b = 3; b < 40; b++)
                        {
                            if (((d >> b) & 1UL) != 0)
                            {
                                bitPairCounts[b]++;
                                break;
                            }
                        }
                    }
                }
            }

            int domBit = -1;
            int domPairs = 0;
            for (int b = 3; b < 40; b++)
            {
                if (bitPairCounts[b] > domPairs)
                {
                    domPairs = bitPairCounts[b];
                    domBit = b;
                }
            }

            res.SuspectBit = domBit;
            res.MirrorPairCount = domPairs;
            res.VaryingAddressBitCount = PopCount(varyingMask & ~0x7UL);

            bool power2Mirror = domBit >= 6 && (domPairs * 2 >= addrs.Count || domPairs >= 4);
            bool collapsedPins = addrs.Count >= 6 && res.VaryingAddressBitCount <= 3 && res.VaryingAddressBitCount >= 1;

            if (power2Mirror || collapsedPins)
            {
                res.IsSuspect = true;
                res.Severity = "err";
                string strideDesc = domBit >= 10
                    ? string.Format("2^{0} ({1} KB)", domBit, (1UL << domBit) / 1024UL)
                    : string.Format("2^{0} ({1} B)", domBit, 1UL << domBit);
                res.Summary = string.Format(
                    "⚠ NGHI ĐỨT/CHẬP ĐƯỜNG ĐỊA CHỈ (Bit A{0} · bước nhảy {1}, {2} cặp đối xứng trên {3} địa chỉ) HOẶC BẨN CHÂN KHE DIMM — KHÔNG vội nhấc chip nhớ DQ! Hãy vệ sinh chân vàng RAM & khe cắm, đo thông mạch đường CA/RA/BG/BA hoặc kiểm tra chân socket CPU.",
                    domBit >= 0 ? domBit : 12, strideDesc, domPairs, addrs.Count);
            }
            else
            {
                res.IsSuspect = false;
                res.Severity = "ok";
                res.Summary = string.Format("Không thấy dấu hiệu đứt đường địa chỉ (CA/RA): {0} địa chỉ phân bố qua {1} bit địa chỉ.", addrs.Count, res.VaryingAddressBitCount);
            }

            return res;
        }

        public static List<RamErrorRecord> CreateSyntheticAddressLineErrors(ulong basePhysical)
        {
            var list = new List<RamErrorRecord>();
            ulong[] offsets = { 0x0000UL, 0x1000UL, 0x3000UL, 0x5000UL };
            ulong faultStride = 1UL << 17; // Bit A17 = 128 KB
            for (int i = 0; i < offsets.Length; i++)
            {
                ulong p1 = (basePhysical & ~0x3FFFFUL) + offsets[i];
                ulong p2 = p1 ^ faultStride;
                list.Add(new RamErrorRecord
                {
                    Timestamp = DateTime.Now,
                    PatternName = "Own Address (Demo Đứt A17)",
                    VirtualAddress = 0x000001A4F0200000UL + (ulong)(i * 8192),
                    PhysicalAddress = p1,
                    HasPhysicalAddress = true,
                    Expected = 0xAAAAAAAAAAAAAAAAUL,
                    Actual = 0xAAAAAAAAAAAAAAAAUL ^ (1UL << 10) ^ (1UL << 25)
                });
                list.Add(new RamErrorRecord
                {
                    Timestamp = DateTime.Now,
                    PatternName = "March C- (Demo Đứt A17)",
                    VirtualAddress = 0x000001A4F0200000UL + (ulong)(i * 8192 + 4096),
                    PhysicalAddress = p2,
                    HasPhysicalAddress = true,
                    Expected = 0x5555555555555555UL,
                    Actual = 0x5555555555555555UL ^ (1UL << 10) ^ (1UL << 25)
                });
            }
            return list;
        }
    }

    public class XmpOverclockResult
    {
        public bool IsOverclocked;
        public bool LikelyOcInstability;
        public int ActiveSpeedMTs;
        public int JedecBaselineMTs;
        public string DramType = "RAM";
        public string Summary = "";
    }

    public static class XmpOverclockDetector
    {
        public static XmpOverclockResult Analyze(List<RamStickInfo> sticks, SpdDecodeResult spd, FaultDiagnosis diag)
        {
            var res = new XmpOverclockResult();
            int maxSpeed = 0;
            string dType = "";

            if (sticks != null)
            {
                for (int i = 0; i < sticks.Count; i++)
                {
                    var s = sticks[i];
                    if (s == null) continue;
                    if (s.SpeedMHz > maxSpeed) maxSpeed = s.SpeedMHz;
                    if (string.IsNullOrEmpty(dType) && !string.IsNullOrEmpty(s.MemoryType)) dType = s.MemoryType.ToUpperInvariant();
                }
            }
            if (string.IsNullOrEmpty(dType) && spd != null && spd.ValidFile)
                dType = (spd.DramGeneration ?? "").ToUpperInvariant();

            int jedec = 3200;
            if (dType.Contains("DDR5") && !dType.Contains("LPDDR5")) jedec = 5600;
            else if (dType.Contains("LPDDR5")) jedec = 6400;
            else if (dType.Contains("LPDDR4")) jedec = 4266;
            else if (dType.Contains("DDR4")) jedec = 3200;
            else if (dType.Contains("DDR3")) jedec = 1600;

            bool spdHasOc = spd != null && spd.ValidFile && (
                (spd.ProfileSummary ?? "").IndexOf("XMP", StringComparison.OrdinalIgnoreCase) >= 0 ||
                (spd.ProfileSummary ?? "").IndexOf("EXPO", StringComparison.OrdinalIgnoreCase) >= 0);

            if (spdHasOc && spd.SpeedMTs > 0 && spd.SpeedMTs < jedec)
                jedec = spd.SpeedMTs;

            res.ActiveSpeedMTs = maxSpeed;
            res.JedecBaselineMTs = jedec;
            res.DramType = string.IsNullOrEmpty(dType) ? "RAM" : dType;
            res.IsOverclocked = maxSpeed > jedec;

            int faultyLanes = 0;
            if (diag != null && diag.LaneErrorCounts != null)
            {
                for (int i = 0; i < 8; i++)
                    if (diag.LaneErrorCounts[i] > 0) faultyLanes++;
            }

            if (res.IsOverclocked)
            {
                res.LikelyOcInstability = (diag != null && diag.TotalErrors > 0 && faultyLanes >= 2);
                res.Summary = string.Format(
                    "⚡ Đang chạy xung cao / XMP-EXPO ({0} {1} MT/s > chuẩn JEDEC {2} MT/s){3}: Hãy vào BIOS tắt XMP/EXPO về xung mặc định rồi test lại 1 vòng trước khi kết luận chết chip RAM!",
                    res.DramType, maxSpeed, jedec,
                    res.LikelyOcInstability ? (" — Lỗi rải " + faultyLanes + " lane rất điển hình cho thiếu áp IMC/VDIMM") : "");
            }
            else if (maxSpeed > 0)
            {
                res.Summary = string.Format("✓ Xung hoạt động {0} {1} MT/s nằm trong ngưỡng JEDEC chuẩn (≤ {2} MT/s).", res.DramType, maxSpeed, jedec);
            }
            else
            {
                res.Summary = "Chưa đọc được xung MT/s từ SMBIOS.";
            }

            return res;
        }
    }

    public class BsodCrashEntry
    {
        public DateTime Time;
        public uint BugCheckCode;
        public string CodeHex { get { return "0x" + BugCheckCode.ToString("X8"); } }
        public string Name;
        public bool IsRamLikely;
        public string Source;
        public string Parameter1Hex;
        public string Hint;
    }

    public class BsodHistoryReport
    {
        public bool IsWinPe;
        public int ScannedDays = 30;
        public int MinidumpFilesFound;
        public int RamRelatedCount;
        public string Summary = "";
        public List<BsodCrashEntry> Entries = new List<BsodCrashEntry>();
    }

    public static class MinidumpAnalyzer
    {
        public static void ClassifyBugCheck(uint code, out string name, out bool isRamLikely, out string hint)
        {
            switch (code)
            {
                case 0x0000001A:
                    name = "MEMORY_MANAGEMENT";
                    isRamLikely = true;
                    hint = "Lỗi bảng trang / quản lý bộ nhớ nhân Windows — Rất đặc trưng của RAM lỗi bit hoặc thiếu áp IMC.";
                    return;
                case 0x0000004E:
                    name = "PFN_LIST_CORRUPT";
                    isRamLikely = true;
                    hint = "Hỏng danh sách trang vật lý PFN — Xác suất rất cao do lỗi ô nhớ RAM vật lý.";
                    return;
                case 0x00000050:
                    name = "PAGE_FAULT_IN_NONPAGED_AREA";
                    isRamLikely = true;
                    hint = "Đọc/ghi sai vùng nhớ Non-Paged — Thường do RAM lật bit hoặc XMP/EXPO không ổn định.";
                    return;
                case 0x0000000A:
                    name = "IRQL_NOT_LESS_OR_EQUAL";
                    isRamLikely = true;
                    hint = "Truy cập sai con trỏ ở IRQL cao — Do RAM lật bit ngầm, ép xung hoặc xung đột driver.";
                    return;
                case 0x00000124:
                    name = "WHEA_UNCORRECTABLE_ERROR";
                    isRamLikely = true;
                    hint = "Lỗi phần cứng cấp CPU / IMC / L3 Cache / ECC không thể tự sửa.";
                    return;
                case 0x000000C2:
                    name = "BAD_POOL_CALLER";
                    isRamLikely = true;
                    hint = "Hỏng con trỏ vùng Kernel Pool — Hay xuất hiện khi RAM hỏng ngầm hoặc lỗi DMA.";
                    return;
                case 0x00000019:
                    name = "BAD_POOL_HEADER";
                    isRamLikely = true;
                    hint = "Header vùng nhớ Kernel Pool bị biến đổi bit trong RAM.";
                    return;
                case 0x0000003B:
                    name = "SYSTEM_SERVICE_EXCEPTION";
                    isRamLikely = true;
                    hint = "Lỗi thực thi syscall nhân — Rất hay gặp khi thiếu áp VDIMM/VSOC/VDDQ hoặc GPU driver.";
                    return;
                case 0x00000139:
                    name = "KERNEL_SECURITY_CHECK_FAILURE";
                    isRamLikely = true;
                    hint = "Hỏng cấu trúc danh sách hoặc cookie bảo mật trong RAM.";
                    return;
                case 0x0000007F:
                    name = "UNEXPECTED_KERNEL_MODE_TRAP";
                    isRamLikely = true;
                    hint = "Double Fault / Lỗi ngăn xếp Kernel trong RAM hoặc quá nhiệt CPU.";
                    return;
                case 0x00000116:
                    name = "VIDEO_TDR_FAILURE";
                    isRamLikely = false;
                    hint = "Treo GPU / Driver đồ họa (nếu dùng iGPU share RAM thì vẫn nên kiểm tra lại RAM!).";
                    return;
                case 0x0000007A:
                case 0x000000F4:
                case 0x00000154:
                    name = "KERNEL_DATA_INPAGE / STORAGE";
                    isRamLikely = false;
                    hint = "Lỗi đọc/ghi ổ cứng SSD/NVMe hoặc pagefile.";
                    return;
                case 0x00000133:
                case 0x0000009F:
                    name = "WATCHDOG / POWER_STATE";
                    isRamLikely = false;
                    hint = "Treo driver hoặc lỗi ACPI/PCIe quản lý nguồn.";
                    return;
                default:
                    name = "BUGCHECK_0x" + code.ToString("X");
                    isRamLikely = false;
                    hint = "Mã lỗi Windows khác (xem chi tiết P1 hoặc đối chiếu driver đang cài).";
                    return;
            }
        }

        public static BsodCrashEntry ParseRawDumpHeaderBytes(byte[] buf, string fileName, DateTime fallbackTime)
        {
            if (buf == null || buf.Length < 48) return null;

            uint sig0 = BitConverter.ToUInt32(buf, 0);
            uint sig1 = BitConverter.ToUInt32(buf, 4);
            uint bugCode = 0;
            ulong p1 = 0;
            DateTime crashTime = fallbackTime;

            // Format 1: Windows Kernel Triage / Full Dump "PAGE" + "DU64" (0x45474150, 0x34365544)
            if (sig0 == 0x45474150U && sig1 == 0x34365544U && buf.Length >= 0x48)
            {
                bugCode = BitConverter.ToUInt32(buf, 0x38);
                p1 = BitConverter.ToUInt64(buf, 0x40);
            }
            // Format 2: 32-bit Windows Dump "PAGE" + "DUMP" (0x45474150, 0x504D5544)
            else if (sig0 == 0x45474150U && sig1 == 0x504D5544U && buf.Length >= 0x24)
            {
                bugCode = BitConverter.ToUInt32(buf, 0x18);
                p1 = BitConverter.ToUInt32(buf, 0x1C);
            }
            // Format 3: Minidump "MDMP" (0x504D444D)
            else if (sig0 == 0x504D444DU && buf.Length >= 64)
            {
                uint numStreams = BitConverter.ToUInt32(buf, 8);
                uint dirRva = BitConverter.ToUInt32(buf, 12);
                uint unixTs = BitConverter.ToUInt32(buf, 20);
                if (unixTs > 946684800U)
                {
                    try { crashTime = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(unixTs).ToLocalTime(); }
                    catch { }
                }

                for (uint s = 0; s < Math.Min(64U, numStreams); s++)
                {
                    int off = (int)(dirRva + s * 12U);
                    if (off < 0 || off + 12 > buf.Length) break;
                    uint sType = BitConverter.ToUInt32(buf, off);
                    uint sSize = BitConverter.ToUInt32(buf, off + 4);
                    uint sRva = BitConverter.ToUInt32(buf, off + 8);
                    if (sType == 6U && sSize >= 48U && (long)sRva + 48L <= buf.Length)
                    {
                        bugCode = BitConverter.ToUInt32(buf, (int)sRva + 8);
                        p1 = BitConverter.ToUInt64(buf, (int)sRva + 40);
                        break;
                    }
                }
            }
            else
            {
                return null;
            }

            if (bugCode == 0) return null;

            string bName, bHint;
            bool ramLike;
            ClassifyBugCheck(bugCode, out bName, out ramLike, out bHint);

            return new BsodCrashEntry
            {
                Time = crashTime,
                BugCheckCode = bugCode,
                Name = bName,
                IsRamLikely = ramLike,
                Source = string.IsNullOrEmpty(fileName) ? "Minidump" : fileName,
                Parameter1Hex = "0x" + p1.ToString("X"),
                Hint = bHint
            };
        }

        public static byte[] CreateSyntheticKernelDump64(uint bugCheckCode, ulong param1)
        {
            byte[] b = new byte[128];
            Buffer.BlockCopy(BitConverter.GetBytes(0x45474150U), 0, b, 0, 4); // "PAGE"
            Buffer.BlockCopy(BitConverter.GetBytes(0x34365544U), 0, b, 4, 4); // "DU64"
            Buffer.BlockCopy(BitConverter.GetBytes(bugCheckCode), 0, b, 0x38, 4);
            Buffer.BlockCopy(BitConverter.GetBytes(param1), 0, b, 0x40, 8);
            return b;
        }

        public static BsodHistoryReport ScanSystem(int maxDays = 30)
        {
            var rep = new BsodHistoryReport { ScannedDays = maxDays, IsWinPe = HardwareInfo.DetectWinPe() };
            DateTime cutoff = DateTime.Now.AddDays(-maxDays);
            var list = new List<BsodCrashEntry>();

            // 1. Binary scan *.dmp files in Windows\Minidump across fixed drives (works in BOTH Windows and WinPE!)
            var searchDirs = new List<string>();
            string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if (!string.IsNullOrEmpty(winDir))
                searchDirs.Add(Path.Combine(winDir, "Minidump"));
            try
            {
                foreach (var drv in DriveInfo.GetDrives())
                {
                    if (drv.IsReady && drv.DriveType == DriveType.Fixed)
                    {
                        string d = Path.Combine(drv.RootDirectory.FullName, @"Windows\Minidump");
                        if (!searchDirs.Exists(x => string.Equals(x, d, StringComparison.OrdinalIgnoreCase)))
                            searchDirs.Add(d);
                    }
                }
            }
            catch { }

            foreach (string dir in searchDirs)
            {
                try
                {
                    if (!Directory.Exists(dir)) continue;
                    string[] files = Directory.GetFiles(dir, "*.dmp");
                    foreach (string f in files)
                    {
                        try
                        {
                            var fi = new FileInfo(f);
                            if (fi.LastWriteTime < cutoff) continue;
                            rep.MinidumpFilesFound++;
                            int readLen = (int)Math.Min(65536L, fi.Length);
                            byte[] hdr = new byte[readLen];
                            using (var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                            {
                                int n = fs.Read(hdr, 0, readLen);
                                if (n < 64) continue;
                            }
                            var entry = ParseRawDumpHeaderBytes(hdr, fi.Name, fi.LastWriteTime);
                            if (entry != null) list.Add(entry);
                        }
                        catch { }
                    }
                }
                catch { }
            }

            // 2. EventLog System BugCheck ID 1001 (only on live Windows, skip on WinPE RAM-disk)
            if (!rep.IsWinPe)
            {
                try
                {
                    using (var evLog = new EventLog("System"))
                    {
                        for (int i = evLog.Entries.Count - 1; i >= 0; i--)
                        {
                            var ev = evLog.Entries[i];
                            if (ev.TimeGenerated < cutoff) break;
                            long eid = ev.InstanceId & 0xFFFF;
                            if (eid == 1001 && (ev.Source.IndexOf("BugCheck", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                                ev.Source.IndexOf("WER-SystemErrorReporting", StringComparison.OrdinalIgnoreCase) >= 0))
                            {
                                var m = Regex.Match(ev.Message ?? "", @"0x([0-9a-fA-F]{1,8})");
                                if (m.Success)
                                {
                                    uint code;
                                    if (uint.TryParse(m.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code) && code != 0)
                                    {
                                        bool dup = list.Exists(x => x.BugCheckCode == code && Math.Abs((x.Time - ev.TimeGenerated).TotalMinutes) < 5);
                                        if (!dup)
                                        {
                                            string nm, hn;
                                            bool rLike;
                                            ClassifyBugCheck(code, out nm, out rLike, out hn);
                                            list.Add(new BsodCrashEntry
                                            {
                                                Time = ev.TimeGenerated,
                                                BugCheckCode = code,
                                                Name = nm,
                                                IsRamLikely = rLike,
                                                Source = "EventLog ID 1001",
                                                Parameter1Hex = "--",
                                                Hint = hn
                                            });
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
                catch { }
            }

            list.Sort((a, b) => b.Time.CompareTo(a.Time));
            if (list.Count > 20) list = list.GetRange(0, 20);
            rep.Entries = list;
            for (int i = 0; i < list.Count; i++)
                if (list[i].IsRamLikely) rep.RamRelatedCount++;

            if (list.Count == 0)
            {
                rep.Summary = rep.IsWinPe
                    ? "Không thấy file *.dmp trên ổ Windows gắn ngoài (0 BSOD)."
                    : string.Format("✓ Sạch BSOD trong {0} ngày qua (0 file Minidump / BugCheck 1001).", maxDays);
            }
            else if (rep.RamRelatedCount > 0)
            {
                rep.Summary = string.Format("⚠ Ghi nhận {0} lần BSOD trong {1} ngày ({2} mã ĐẶC TRƯNG LỖI RAM/IMC như {3})!",
                    list.Count, maxDays, rep.RamRelatedCount, list[0].CodeHex + " " + list[0].Name);
            }
            else
            {
                rep.Summary = string.Format("Ghi nhận {0} lần BSOD trong {1} ngày nhưng thiên về Driver/GPU/Ổ cứng (mã gần nhất: {2}).",
                    list.Count, maxDays, list[0].CodeHex + " " + list[0].Name);
            }

            return rep;
        }
    }

    public static class FaultDecisionTreeBuilder
    {
        public static List<string> Build(
            FaultDiagnosis diag,
            WheaErrorSummary whea,
            List<RamStickInfo> sticks,
            DimmLocateResult loc,
            ThermalAnalysis therm,
            AddressLineFaultResult addrFault,
            XmpOverclockResult xmp,
            BsodHistoryReport bsod)
        {
            var steps = new List<string>();
            long totErr = diag != null ? diag.TotalErrors : 0;
            int wheaCnt = whea != null ? whea.TotalEvents : 0;

            if (totErr == 0 && wheaCnt == 0)
            {
                steps.Add("1. [Đạt chuẩn] Không ghi nhận lỗi dữ liệu hay WHEA/ECC trong lượt quét hiện tại.");
                if (bsod != null && bsod.RamRelatedCount > 0)
                    steps.Add("2. [Chú ý BSOD cũ] Máy từng BSOD nghi RAM (" + bsod.Entries[0].Name + ") -> Nên boot USB WinPE để quét 97–99% vùng kernel Windows hoặc chạy chế độ 'Cold-to-Hot + Deep Bit-Fade Soak'.");
                else
                    steps.Add("2. [Khuyến nghị] Nếu máy bị lỗi lúc mới bật nguội hoặc sau 1 giờ nóng máy, hãy chạy thử chế độ 'Cold-to-Hot Soak' hoặc tăng số vòng Burn-in.");
                return steps;
            }

            int stepNo = 1;
            int faultyLanes = 0;
            if (diag != null && diag.LaneErrorCounts != null)
                for (int i = 0; i < 8; i++) if (diag.LaneErrorCounts[i] > 0) faultyLanes++;

            // Gate 1: XMP / Overclock
            if (xmp != null && xmp.IsOverclocked && faultyLanes >= 2)
            {
                steps.Add(string.Format("{0}. [HẠ XUNG XMP/EXPO TRƯỚC] RAM đang chạy {1} MT/s (> JEDEC {2} MT/s) và lỗi rải {3} lane -> Vào BIOS tắt XMP/EXPO về mặc định rồi test lại 1 vòng TRƯỚC KHI nhấc chip!",
                    stepNo++, xmp.ActiveSpeedMTs, xmp.JedecBaselineMTs, faultyLanes));
            }

            // Gate 2: Address line / DIMM contact fault
            if (addrFault != null && addrFault.IsSuspect)
            {
                steps.Add(string.Format("{0}. [KHÔNG NHẤC NHẦM CHIP DQ] Phát hiện đối xứng địa chỉ Bit A{1} -> Vệ sinh chân vàng RAM/khe DIMM, đo thông mạch đường địa chỉ CA/RA/BA và kiểm tra chân socket CPU.",
                    stepNo++, addrFault.SuspectBit >= 0 ? addrFault.SuspectBit : 12));
            }

            // Gate 3: Stick / Onboard / Channel selection
            bool isLpddr = sticks != null && sticks.Exists(s => (s.MemoryType ?? "").ToUpperInvariant().Contains("LPDDR"));
            if (isLpddr)
            {
                if (diag != null && diag.FaultyPhysicalPages.Count > 0 && diag.FaultyPhysicalPages.Count <= 64)
                    steps.Add(string.Format("{0}. [CỨU RAM ONBOARD 1 CHẠM] Chỉ hỏng {1} trang vật lý (PFN) -> Vào 'Cứu hộ & Nhật ký -> Khóa PFN Onboard' bấm khóa ngay để Windows né vĩnh viễn vùng nhớ lỗi!", stepNo++, diag.FaultyPhysicalPages.Count));
                else
                    steps.Add(string.Format("{0}. [RAM HÀN ONBOARD] Lỗi diện rộng ({1} lane) -> Dùng mục 'Sơ đồ PCB & Dò nhiệt 2 mặt' xác định cụm chip DQ cần đóng lại / thay thế.", stepNo++, Math.Max(1, faultyLanes)));
            }
            else if (sticks != null && sticks.Count == 1)
            {
                var s0 = sticks[0];
                steps.Add(string.Format("{0}. [CHỐT THANH DUY NHẤT] {1} ({2} {3}) đang lỗi — Kiểm tra sơ đồ PCB để xem chip C1..C8 nào đỏ.",
                    stepNo++, s0.DeviceLocator, s0.Manufacturer, s0.PartNumber));
            }
            else if (sticks != null && sticks.Count > 1)
            {
                if (loc != null && loc.Confidence == "Cao" && loc.SuspectStick != null)
                    steps.Add(string.Format("{0}. [ĐỊNH VỊ KÊNH {1}] Nghi {2} ({3} · tỷ lệ {4:0}%) -> Dùng 'Wizard Đảo khe / Tách thanh' đảo vị trí để chốt 100% thanh vs khe mainboard.",
                        stepNo++, loc.DominantChannel == 0 ? "A" : "B", loc.SuspectStick.DeviceLocator, loc.SuspectStick.PartNumber, loc.DominantShare * 100.0));
                else
                    steps.Add(string.Format("{0}. [TÁCH {1} THANH ĐA KÊNH] Chạy 'Wizard Đảo khe / Tách thanh' (chế độ Đảo chéo hoặc Cắm lẻ từng thanh) để phân biệt hỏng thanh RAM hay hỏng khe Mainboard.", stepNo++, sticks.Count));
            }

            // Gate 4: Thermal vs Hard & Dual-Rank
            if (therm != null && therm.ClassColor == "warn" && therm.Classification.IndexOf("NHIỆT", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                steps.Add(string.Format("{0}. [LỖI PHỤ THUỘC NHIỆT] Lỗi chỉ bùng phát khi nóng -> Tối ưu tản nhiệt, tăng áp VDIMM nhẹ hoặc nới tRFC.", stepNo++));
            }
            else if (faultyLanes >= 1)
            {
                steps.Add(string.Format("{0}. [XÁC ĐỊNH MẶT CHIP (Nếu 2Rx8)] Dùng 'Dò nhiệt 2 mặt Geiger' kết hợp khò ~60°C / xịt lạnh từng IC C1..C8 thuộc lane đỏ để không nhấc nhầm mặt trước/mặt sau.", stepNo++));
            }

            return steps;
        }
    }

    public class WizardRunSnapshot
    {
        public bool Recorded;
        public string Note = "";
        public long TotalErrors;
        public int DominantChannel = -1; // 0=A, 1=B, -1=unknown/mixed
        public string LanesSummary = "";
        public string TimestampText = "";
    }

    public class StickIsolationWizard
    {
        public int Mode; // 0 = Swap 2 sticks A<->B, 1 = Test single sticks on same good slot
        public WizardRunSnapshot RunA = new WizardRunSnapshot();
        public WizardRunSnapshot RunB = new WizardRunSnapshot();

        public void Reset()
        {
            RunA = new WizardRunSnapshot();
            RunB = new WizardRunSnapshot();
        }

        public string Evaluate()
        {
            if (!RunA.Recorded && !RunB.Recorded)
                return "Hướng dẫn:\n1. Chọn chế độ (Đảo chéo 2 thanh hoặc Test lẻ từng thanh trên 1 khe chuẩn).\n2. Chạy test cấu hình ban đầu rồi bấm 'Ghi kết quả Lượt A'.\n3. Tắt/đảo thanh RAM theo hướng dẫn, chạy test lại rồi bấm 'Ghi kết quả Lượt B'.";
            if (RunA.Recorded && !RunB.Recorded)
                return string.Format("✓ Đã lưu Lượt A ({0} lỗi · {1}).\nBước tiếp theo: {2}, chạy kiểm tra rồi bấm 'Ghi kết quả Lượt B'!",
                    RunA.TotalErrors, string.IsNullOrEmpty(RunA.LanesSummary) ? "Không rõ lane" : RunA.LanesSummary,
                    Mode == 0 ? "Đổi chỗ 2 thanh RAM cho nhau giữa 2 khe" : "Tháo Thanh #1 ra và cắm Thanh #2 vào ĐÚNG khe vừa test");
            if (!RunA.Recorded && RunB.Recorded)
                return "Chưa có dữ liệu Lượt A. Hãy ghi Lượt A trước hoặc xóa làm lại.";

            if (Mode == 0)
            {
                if (RunA.TotalErrors > 0 && RunB.TotalErrors == 0)
                    return "✓ SAU KHI ĐẢO KHE ĐÃ HẾT LỖI (0 lỗi)!\nNguyên nhân cao nhất: Chân vàng RAM hoặc khe DIMM bị oxy hóa / lỏng tiếp xúc trước đó. Hãy vệ sinh kỹ bằng dung dịch cồn/RP7 không dầu và chạy Burn-in 4 vòng để chốt.";
                if (RunA.TotalErrors == 0 && RunB.TotalErrors == 0)
                    return "✓ Cả Lượt A và Lượt B đều 0 lỗi (Ổn định).";
                if (RunA.DominantChannel >= 0 && RunB.DominantChannel >= 0)
                {
                    if (RunA.DominantChannel != RunB.DominantChannel)
                        return string.Format("🎯 CHỐT KẾT LUẬN: LỖI ĐI THEO THANH RAM!\nKênh báo lỗi đã di chuyển từ Kênh {0} sang Kênh {1} theo thanh RAM vừa đảo -> Mainboard & Khe DIMM hoàn toàn bình thường. Thanh vừa chuyển sang Kênh {1} chính là THANH HỎNG!",
                            (char)('A' + RunA.DominantChannel), (char)('A' + RunB.DominantChannel));
                    return string.Format("🎯 CHỐT KẾT LUẬN: LỖI NẰM TẠI KHE CẮM MAINBOARD HOẶC KÊNH CPU IMC (Kênh {0})!\nDù đã đảo 2 thanh RAM nhưng lỗi vẫn đứng yên tại Kênh {0} -> Thanh RAM có thể vẫn tốt! Hãy vệ sinh khe DIMM {0}, kiểm tra chân socket CPU hoặc đường mạch data từ khe tới CPU.",
                        (char)('A' + RunA.DominantChannel));
                }
                return "⚠ Cả hai lượt đều phát sinh lỗi nhưng chưa rõ Kênh A/B riêng biệt (do test chưa có địa chỉ vật lý AWE hoặc cả 2 kênh cùng lỗi). Hãy chuyển sang 'Chế độ 2: Cắm lẻ TỪNG THANH trên cùng 1 khe' để chốt 100%!";
            }
            else
            {
                if (RunA.TotalErrors > 0 && RunB.TotalErrors == 0)
                    return string.Format("🎯 CHỐT 100%: HỎNG THANH RAM #1 (Lượt A: {0} lỗi · {1})!\nThanh RAM #2 (Lượt B: 0 lỗi) và khe DIMM đều hoàn toàn bình thường.", RunA.TotalErrors, RunA.LanesSummary);
                if (RunA.TotalErrors == 0 && RunB.TotalErrors > 0)
                    return string.Format("🎯 CHỐT 100%: HỎNG THANH RAM #2 (Lượt B: {0} lỗi · {1})!\nThanh RAM #1 (Lượt A: 0 lỗi) và khe DIMM đều hoàn toàn bình thường.", RunB.TotalErrors, RunB.LanesSummary);
                if (RunA.TotalErrors > 0 && RunB.TotalErrors > 0)
                    return "⚠ CẢ HAI THANH ĐỀU BÁO LỖI KHI CẮM TRÊN CÙNG KHE NÀY!\nRất nghi ngờ HỎNG KHE CẮM MAINBOARD, mất áp VDIMM/VTT, lỗi chân CPU IMC hoặc đang bật XMP không tương thích -> Đổi sang cắm thử khe khác trên mainboard hoặc tắt XMP ngay!";
                return "ℹ Cả 2 thanh test lẻ đều 0 lỗi — nếu trước đó cắm 2 thanh bị lỗi -> Lỗi xung đột Dual-Channel hoặc thiếu áp IMC (VCCSA / VSOC) khi chạy 2 kênh!";
            }
        }
    }

    /// <summary>
    /// Zero-dependency ISO/IEC 18004 QR Code encoder (Byte mode, ECC Level L, Versions 1..5 -> up to 106 UTF-8 bytes).
    /// Produces both a 2D boolean matrix (for WinForms GDI+ rendering) and compact SVG markup (for HTML reports).
    /// </summary>
    public static class QrCodeGenerator
    {
        private static readonly int[] DataCodewordsL = { 0, 19, 34, 55, 80, 108 };
        private static readonly int[] EcCodewordsL = { 0, 7, 10, 15, 20, 26 };
        private static readonly byte[] GfExp = new byte[512];
        private static readonly byte[] GfLog = new byte[256];

        static QrCodeGenerator()
        {
            int x = 1;
            for (int i = 0; i < 255; i++)
            {
                GfExp[i] = (byte)x;
                GfLog[x] = (byte)i;
                x <<= 1;
                if ((x & 0x100) != 0) x ^= 0x11D;
            }
            for (int i = 255; i < 512; i++) GfExp[i] = GfExp[i - 255];
        }

        private static byte GfMul(byte a, byte b)
        {
            if (a == 0 || b == 0) return 0;
            return GfExp[GfLog[a] + GfLog[b]];
        }

        private static byte[] ComputeRsEcc(byte[] data, int ecLen)
        {
            // Generator polynomial of degree ecLen: prod_{i=0..ecLen-1} (x - alpha^i)
            byte[] gen = new byte[ecLen + 1];
            gen[0] = 1;
            for (int i = 0; i < ecLen; i++)
            {
                byte factor = GfExp[i];
                for (int j = i + 1; j >= 1; j--)
                    gen[j] = (byte)(gen[j] ^ GfMul(gen[j - 1], factor));
            }

            byte[] rem = new byte[ecLen];
            for (int i = 0; i < data.Length; i++)
            {
                byte lead = (byte)(data[i] ^ rem[0]);
                Array.Copy(rem, 1, rem, 0, ecLen - 1);
                rem[ecLen - 1] = 0;
                if (lead != 0)
                {
                    for (int j = 0; j < ecLen; j++)
                        rem[j] ^= GfMul(gen[j + 1], lead);
                }
            }
            return rem;
        }

        private static void PlaceFinder(bool[,] mod, bool[,] func, int r0, int c0, int size)
        {
            for (int dr = -1; dr <= 7; dr++)
            {
                for (int dc = -1; dc <= 7; dc++)
                {
                    int r = r0 + dr, c = c0 + dc;
                    if (r < 0 || c < 0 || r >= size || c >= size) continue;
                    func[r, c] = true;
                    bool dark = (dr >= 0 && dr <= 6 && dc >= 0 && dc <= 6) &&
                                (dr == 0 || dr == 6 || dc == 0 || dc == 6 || (dr >= 2 && dr <= 4 && dc >= 2 && dc <= 4));
                    mod[r, c] = dark;
                }
            }
        }

        private static void PlaceAlignment(bool[,] mod, bool[,] func, int cr, int cc)
        {
            for (int dr = -2; dr <= 2; dr++)
            {
                for (int dc = -2; dc <= 2; dc++)
                {
                    int r = cr + dr, c = cc + dc;
                    func[r, c] = true;
                    mod[r, c] = (Math.Abs(dr) == 2 || Math.Abs(dc) == 2 || (dr == 0 && dc == 0));
                }
            }
        }

        private static void DrawFormatBits(bool[,] mod, bool[,] func, int size, int maskId)
        {
            // ECC Level L = 01
            int data = (1 << 3) | (maskId & 7);
            int rem = data << 10;
            for (int i = 14; i >= 10; i--)
                if (((rem >> i) & 1) != 0) rem ^= (0x537 << (i - 10));
            int fmt = ((data << 10) | rem) ^ 0x5412;

            for (int i = 0; i <= 5; i++)
            {
                bool bit = ((fmt >> (14 - i)) & 1) != 0;
                mod[8, i] = bit; func[8, i] = true;
                mod[size - 1 - i, 8] = bit; func[size - 1 - i, 8] = true;
            }
            {
                bool b8 = ((fmt >> 8) & 1) != 0;
                mod[8, 7] = b8; func[8, 7] = true;
                mod[size - 7, 8] = b8; func[size - 7, 8] = true;
            }
            {
                bool b7 = ((fmt >> 7) & 1) != 0;
                mod[8, 8] = b7; func[8, 8] = true;
                mod[8, size - 8] = b7; func[8, size - 8] = true;
            }
            {
                bool b6 = ((fmt >> 6) & 1) != 0;
                mod[7, 8] = b6; func[7, 8] = true;
                mod[8, size - 7] = b6; func[8, size - 7] = true;
            }
            for (int i = 0; i <= 5; i++)
            {
                bool bit = ((fmt >> (5 - i)) & 1) != 0;
                mod[5 - i, 8] = bit; func[5 - i, 8] = true;
                mod[8, size - 6 + i] = bit; func[8, size - 6 + i] = true;
            }
        }

        private static bool MaskAt(int maskId, int r, int c)
        {
            switch (maskId)
            {
                case 0: return ((r + c) & 1) == 0;
                case 1: return (r & 1) == 0;
                case 2: return (c % 3) == 0;
                case 3: return ((r + c) % 3) == 0;
                case 4: return (((r >> 1) + (c / 3)) & 1) == 0;
                case 5: return ((r * c) & 1) + ((r * c) % 3) == 0;
                case 6: return ((((r * c) & 1) + ((r * c) % 3)) & 1) == 0;
                default: return ((((r + c) & 1) + ((r * c) % 3)) & 1) == 0;
            }
        }

        private static int PenaltyScore(bool[,] m, int size)
        {
            int pen = 0;
            for (int r = 0; r < size; r++)
            {
                int runCol = 1;
                int runRow = 1;
                for (int c = 1; c < size; c++)
                {
                    if (m[r, c] == m[r, c - 1]) runCol++;
                    else { if (runCol >= 5) pen += 3 + (runCol - 5); runCol = 1; }
                    if (m[c, r] == m[c - 1, r]) runRow++;
                    else { if (runRow >= 5) pen += 3 + (runRow - 5); runRow = 1; }
                }
                if (runCol >= 5) pen += 3 + (runCol - 5);
                if (runRow >= 5) pen += 3 + (runRow - 5);
            }
            for (int r = 0; r < size - 1; r++)
                for (int c = 0; c < size - 1; c++)
                    if (m[r, c] == m[r, c + 1] && m[r, c] == m[r + 1, c] && m[r, c] == m[r + 1, c + 1]) pen += 3;
            return pen;
        }

        public static bool[,] EncodeText(string text)
        {
            if (string.IsNullOrEmpty(text)) return null;
            byte[] utf8 = Encoding.UTF8.GetBytes(text);
            int ver = 0;
            for (int v = 1; v <= 5; v++)
            {
                int maxBytes = (DataCodewordsL[v] * 8 - 12) / 8;
                if (utf8.Length <= maxBytes) { ver = v; break; }
            }
            if (ver == 0) return null;

            int dataCws = DataCodewordsL[ver];
            int ecCws = EcCodewordsL[ver];
            int size = 17 + 4 * ver;

            // Build bit stream: Mode 0100 (4 bits) + Length (8 bits) + utf8 bytes + 0000 terminator + pad 0xEC / 0x11
            var bits = new List<int>(dataCws * 8);
            Action<int, int> pushBits = (val, n) =>
            {
                for (int i = n - 1; i >= 0; i--) bits.Add((val >> i) & 1);
            };
            pushBits(4, 4);
            pushBits(utf8.Length, 8);
            for (int i = 0; i < utf8.Length; i++) pushBits(utf8[i], 8);
            int termLen = Math.Min(4, dataCws * 8 - bits.Count);
            pushBits(0, termLen);
            while ((bits.Count & 7) != 0) bits.Add(0);

            byte[] dataBytes = new byte[dataCws];
            int cwIdx = 0;
            for (int i = 0; i < bits.Count; i += 8)
            {
                int b = 0;
                for (int k = 0; k < 8; k++) b = (b << 1) | bits[i + k];
                dataBytes[cwIdx++] = (byte)b;
            }
            bool toggle = false;
            while (cwIdx < dataCws)
            {
                dataBytes[cwIdx++] = toggle ? (byte)0x11 : (byte)0xEC;
                toggle = !toggle;
            }

            byte[] eccBytes = ComputeRsEcc(dataBytes, ecCws);
            byte[] stream = new byte[dataCws + ecCws];
            Array.Copy(dataBytes, 0, stream, 0, dataCws);
            Array.Copy(eccBytes, 0, stream, dataCws, ecCws);

            bool[,] mod = new bool[size, size];
            bool[,] func = new bool[size, size];

            PlaceFinder(mod, func, 0, 0, size);
            PlaceFinder(mod, func, 0, size - 7, size);
            PlaceFinder(mod, func, size - 7, 0, size);
            if (ver >= 2) PlaceAlignment(mod, func, size - 7, size - 7);

            for (int i = 8; i < size - 8; i++)
            {
                func[6, i] = true; mod[6, i] = (i & 1) == 0;
                func[i, 6] = true; mod[i, 6] = (i & 1) == 0;
            }
            func[size - 8, 8] = true; mod[size - 8, 8] = true;
            DrawFormatBits(mod, func, size, 0); // reserve format strips in func[,]

            // Zigzag data placement
            int bitPos = 0;
            int totalBits = stream.Length * 8;
            bool upward = true;
            for (int colRight = size - 1; colRight >= 1; colRight -= 2)
            {
                if (colRight == 6) colRight = 5;
                for (int step = 0; step < size; step++)
                {
                    int r = upward ? (size - 1 - step) : step;
                    for (int dc = 0; dc < 2; dc++)
                    {
                        int c = colRight - dc;
                        if (!func[r, c])
                        {
                            bool bit = false;
                            if (bitPos < totalBits)
                            {
                                bit = ((stream[bitPos >> 3] >> (7 - (bitPos & 7))) & 1) != 0;
                                bitPos++;
                            }
                            mod[r, c] = bit;
                        }
                    }
                }
                upward = !upward;
            }

            // Pick lowest-penalty mask
            int bestScore = int.MaxValue;
            bool[,] best = null;
            for (int mId = 0; mId < 8; mId++)
            {
                bool[,] cand = new bool[size, size];
                for (int r = 0; r < size; r++)
                    for (int c = 0; c < size; c++)
                        cand[r, c] = func[r, c] ? mod[r, c] : (mod[r, c] ^ MaskAt(mId, r, c));
                DrawFormatBits(cand, new bool[size, size], size, mId);
                int sc = PenaltyScore(cand, size);
                if (sc < bestScore) { bestScore = sc; best = cand; }
            }

            return best;
        }

        public static string ToSvg(string text, int pixelSize = 108)
        {
            bool[,] m = EncodeText(text);
            if (m == null) return "";
            int n = m.GetLength(0);
            int q = 3;
            int full = n + q * 2;
            var d = new StringBuilder(4096);
            for (int r = 0; r < n; r++)
                for (int c = 0; c < n; c++)
                    if (m[r, c]) d.AppendFormat("M{0},{1}h1v1h-1z", c + q, r + q);

            return string.Format(
                "<svg width='{0}' height='{0}' viewBox='0 0 {1} {1}' shape-rendering='crispEdges' xmlns='http://www.w3.org/2000/svg'><rect width='{1}' height='{1}' rx='2' fill='#ffffff'/><path fill='#0f172a' d='{2}'/></svg>",
                pixelSize, full, d);
        }
    }
}
