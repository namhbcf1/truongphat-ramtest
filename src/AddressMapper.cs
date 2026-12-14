using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace RamTestPro
{
    public enum MemControllerFamily
    {
        Unknown,
        IntelCore8to11,
        IntelCore12to14,
        IntelCoreUltra,
        AmdZen2,
        AmdZen3,
        AmdZen4,
        AmdZen5
    }

    public class RowConflictCalibration
    {
        public bool Supported;
        public double BaseCycles;
        public double PeakConflictCycles;
        public double ConflictRatio;
        public int StrongestBankBit = -1;
        public string Summary = "";
    }

    public class DramCoordinate
    {
        public ulong PhysicalAddress;
        public int Channel;
        public int Rank;
        public int BankGroup;
        public int Bank;
        public int Row;
        public int Column;

        public string ChannelName { get { return "Kênh " + (char)('A' + Channel); } }

        public string ShortText
        {
            get
            {
                return string.Format("{0} · Rank {1} · BG{2}/B{3} · Row 0x{4:X} · Col 0x{5:X}",
                    ChannelName, Rank, BankGroup, Bank, Row, Column);
            }
        }
    }

    public class DimmLocateResult
    {
        public MemControllerFamily Family;
        public string ProfileName = "Chưa xác định";
        public bool Applicable;
        public string NotApplicableReason = "";
        public int ErrorsWithPhysical;
        public int UniqueAddresses;
        public int[] ChannelCounts = new int[2];
        public int[] RankCounts = new int[2];
        public int DominantChannel = -1;
        public int DominantRank = -1;
        public double DominantShare;
        public string Confidence = "--";
        public string ConfidenceColor = "muted";
        public RamStickInfo SuspectStick;
        public string Verdict = "Chưa có lỗi để định vị.";
        public List<string> Notes = new List<string>();
        public List<KeyValuePair<RamErrorRecord, DramCoordinate>> Mapped = new List<KeyValuePair<RamErrorRecord, DramCoordinate>>();
    }

    /// <summary>
    /// Physical address -> Channel / Rank / Bank / Row decoder.
    /// The XOR hash functions used by Intel and AMD memory controllers are NOT officially documented;
    /// the masks below come from public reverse-engineering research (DRAMA, Blacksmith, ZenHammer, ...)
    /// and may differ per BIOS/interleave setting. Every result is therefore SELF-VALIDATED:
    /// errors coming from one faulty DIMM must consistently fall on the same channel. If the hash were
    /// wrong, errors would scatter ~50/50 and the confidence is reported as LOW.
    /// </summary>
    public static class AddressMapper
    {
        private class HashProfile
        {
            public string Name;
            public ulong ChannelMask;
            public ulong RankMask;
            public ulong[] BankGroupMasks;
            public ulong[] BankMasks;
            public int RowShift;
            public int RowBits;
            public int ColShift;
            public int ColBits;
        }

        private static ulong Bits(params int[] bits)
        {
            ulong m = 0;
            for (int i = 0; i < bits.Length; i++) m |= (1UL << bits[i]);
            return m;
        }

        private static int Parity(ulong v)
        {
            v ^= v >> 32; v ^= v >> 16; v ^= v >> 8; v ^= v >> 4; v ^= v >> 2; v ^= v >> 1;
            return (int)(v & 1UL);
        }

        private static HashProfile GetProfile(MemControllerFamily fam, bool ddr5)
        {
            switch (fam)
            {
                case MemControllerFamily.IntelCore8to11:
                    return new HashProfile
                    {
                        Name = "Intel Core 8–11th Gen · DDR4 (hash DRAMA đảo ngược công khai)",
                        ChannelMask = Bits(7, 8, 12, 13, 18, 19),
                        RankMask = Bits(16, 20),
                        BankGroupMasks = new[] { Bits(6, 13), Bits(14, 18) },
                        BankMasks = new[] { Bits(15, 19), Bits(17, 21) },
                        RowShift = 18,
                        RowBits = 17,
                        ColShift = 3,
                        ColBits = 10
                    };
                case MemControllerFamily.IntelCore12to14:
                    return new HashProfile
                    {
                        Name = ddr5 ? "Intel Core 12–14th Gen · DDR5 (hash XOR đảo ngược công khai)" : "Intel Core 12–14th Gen · DDR4 (hash XOR đảo ngược công khai)",
                        ChannelMask = Bits(7, 8, 9, 12, 13, 18, 19),
                        RankMask = Bits(15, 19),
                        BankGroupMasks = ddr5 ? new[] { Bits(6, 13), Bits(14, 18), Bits(16, 20) } : new[] { Bits(6, 13), Bits(14, 18) },
                        BankMasks = new[] { Bits(16, 20), Bits(17, 21) },
                        RowShift = 18,
                        RowBits = ddr5 ? 16 : 17,
                        ColShift = 3,
                        ColBits = 10
                    };
                case MemControllerFamily.IntelCoreUltra:
                    return new HashProfile
                    {
                        Name = "Intel Core Ultra (Meteor/Arrow Lake) · DDR5/LPDDR5X",
                        ChannelMask = Bits(7, 8, 9, 12, 14, 18, 20),
                        RankMask = Bits(16, 20),
                        BankGroupMasks = new[] { Bits(6, 13), Bits(15, 19), Bits(17, 21) },
                        BankMasks = new[] { Bits(16, 21), Bits(18, 22) },
                        RowShift = 18,
                        RowBits = 16,
                        ColShift = 3,
                        ColBits = 10
                    };
                case MemControllerFamily.AmdZen2:
                    return new HashProfile
                    {
                        Name = "AMD Zen 2 (Ryzen 3000/4000) · DDR4",
                        ChannelMask = Bits(8, 12, 14, 16, 18, 20),
                        RankMask = Bits(16, 20),
                        BankGroupMasks = new[] { Bits(9, 17), Bits(10, 18) },
                        BankMasks = new[] { Bits(11, 19), Bits(13, 21) },
                        RowShift = 18,
                        RowBits = 17,
                        ColShift = 3,
                        ColBits = 10
                    };
                case MemControllerFamily.AmdZen3:
                    return new HashProfile
                    {
                        Name = "AMD Zen 3 · DDR4 (hash ZenHammer đảo ngược công khai)",
                        ChannelMask = Bits(8, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21),
                        RankMask = Bits(17, 21),
                        BankGroupMasks = new[] { Bits(9, 18), Bits(10, 19) },
                        BankMasks = new[] { Bits(11, 20), Bits(14, 22) },
                        RowShift = 18,
                        RowBits = 17,
                        ColShift = 3,
                        ColBits = 10
                    };
                case MemControllerFamily.AmdZen4:
                    return new HashProfile
                    {
                        Name = "AMD Zen 4 (Ryzen 7000/8000) · DDR5 (hash ZenHammer đảo ngược công khai)",
                        ChannelMask = Bits(8, 12, 14, 16, 18, 20, 22, 24, 26, 28, 30),
                        RankMask = Bits(18, 22),
                        BankGroupMasks = new[] { Bits(9, 19), Bits(10, 20), Bits(11, 21) },
                        BankMasks = new[] { Bits(13, 23), Bits(15, 25) },
                        RowShift = 18,
                        RowBits = 16,
                        ColShift = 3,
                        ColBits = 10
                    };
                case MemControllerFamily.AmdZen5:
                    return new HashProfile
                    {
                        Name = "AMD Zen 5 (Ryzen 9000/AI 300) · DDR5",
                        ChannelMask = Bits(8, 12, 14, 16, 18, 20, 22, 24, 26, 28, 30),
                        RankMask = Bits(18, 22),
                        BankGroupMasks = new[] { Bits(9, 19), Bits(10, 20), Bits(11, 21) },
                        BankMasks = new[] { Bits(13, 23), Bits(15, 25) },
                        RowShift = 18,
                        RowBits = 16,
                        ColShift = 3,
                        ColBits = 10
                    };
                default:
                    return new HashProfile
                    {
                        Name = "Chung (interleave XOR mặc định)",
                        ChannelMask = Bits(7, 8, 9, 12, 13, 18, 19),
                        RankMask = Bits(15, 19),
                        BankGroupMasks = new[] { Bits(6, 13), Bits(14, 18) },
                        BankMasks = new[] { Bits(16, 20), Bits(17, 21) },
                        RowShift = 18,
                        RowBits = 17,
                        ColShift = 3,
                        ColBits = 10
                    };
            }
        }

        public static MemControllerFamily DetectFamily(string cpuName)
        {
            string c = (cpuName ?? "").ToUpperInvariant();
            if (c.Contains("INTEL"))
            {
                if (c.Contains("CORE(TM) ULTRA") || c.Contains("CORE ULTRA"))
                    return MemControllerFamily.IntelCoreUltra;
                var m = Regex.Match(c, @"I[3579]-(\d{4,5})");
                if (m.Success)
                {
                    string num = m.Groups[1].Value;
                    if (num.StartsWith("12") || num.StartsWith("13") || num.StartsWith("14")) return MemControllerFamily.IntelCore12to14;
                    if (num.StartsWith("8") || num.StartsWith("9") || num.StartsWith("10") || num.StartsWith("11")) return MemControllerFamily.IntelCore8to11;
                }
                if (c.Contains("12TH GEN") || c.Contains("13TH GEN") || c.Contains("14TH GEN")) return MemControllerFamily.IntelCore12to14;
                if (c.Contains("10TH GEN") || c.Contains("11TH GEN") || c.Contains("8TH GEN") || c.Contains("9TH GEN")) return MemControllerFamily.IntelCore8to11;
                return MemControllerFamily.Unknown;
            }
            if (c.Contains("AMD") || c.Contains("RYZEN"))
            {
                if (c.Contains("AI 9") || c.Contains("AI 7") || c.Contains("AI 5") || c.Contains("AI 3"))
                    return MemControllerFamily.AmdZen5;
                var m = Regex.Match(c, @"RYZEN\s+\d\s+(?:PRO\s+)?(\d{4})");
                if (m.Success)
                {
                    int n = int.Parse(m.Groups[1].Value);
                    int series = n / 1000;
                    if (series == 9) return MemControllerFamily.AmdZen5;
                    if (series == 7 || series == 8) return MemControllerFamily.AmdZen4;
                    if (series == 5 || series == 6)
                    {
                        if (n == 5500 && !c.Contains("X") && !c.Contains("GT")) return MemControllerFamily.AmdZen3;
                        return (n == 5300 || n == 5500 || n == 5700) && c.Contains("U") ? MemControllerFamily.AmdZen2 : MemControllerFamily.AmdZen3;
                    }
                    if (series == 3 || series == 4) return MemControllerFamily.AmdZen2;
                }
                return MemControllerFamily.Unknown;
            }
            return MemControllerFamily.Unknown;
        }

        public static DramCoordinate Decode(ulong pa, MemControllerFamily fam, bool ddr5)
        {
            var p = GetProfile(fam, ddr5);
            var d = new DramCoordinate { PhysicalAddress = pa };
            d.Channel = Parity(pa & p.ChannelMask);
            d.Rank = Parity(pa & p.RankMask);
            int bg = 0;
            for (int i = 0; i < p.BankGroupMasks.Length; i++) bg |= Parity(pa & p.BankGroupMasks[i]) << i;
            int bk = 0;
            for (int i = 0; i < p.BankMasks.Length; i++) bk |= Parity(pa & p.BankMasks[i]) << i;
            d.BankGroup = bg;
            d.Bank = bk;
            d.Row = (int)((pa >> p.RowShift) & ((1UL << p.RowBits) - 1));
            d.Column = (int)((pa >> p.ColShift) & ((1UL << p.ColBits) - 1));
            return d;
        }

        /// <summary>Returns 0/1 parsed channel or controller index of an SMBIOS locator, -1 if unknown.</summary>
        public static int ParseStickChannel(RamStickInfo s)
        {
            string txt = ((s.DeviceLocator ?? "") + " " + (s.BankLocator ?? "")).ToUpperInvariant();
            var m = Regex.Match(txt, @"CONTROLLER\s*([0-9])");
            if (m.Success) return int.Parse(m.Groups[1].Value);
            m = Regex.Match(txt, @"CHANNEL\s*([A-H])");
            if (m.Success) return m.Groups[1].Value[0] - 'A';
            m = Regex.Match(txt, @"(?:DIMM|SLOT)[\s_-]*([A-H])\s*[0-9]?");
            if (m.Success) return m.Groups[1].Value[0] - 'A';
            m = Regex.Match(txt, @"\b([AB])[12]\b");
            if (m.Success) return m.Groups[1].Value[0] - 'A';
            m = Regex.Match(txt, @"CHANNEL\s*([0-9])");
            if (m.Success) return int.Parse(m.Groups[1].Value);
            return -1;
        }

        public static DimmLocateResult Locate(IReadOnlyList<RamErrorRecord> errors, List<RamStickInfo> sticks, string cpuName)
        {
            var res = new DimmLocateResult();
            res.Family = DetectFamily(cpuName);
            bool ddr5 = false, lpddr = false;
            if (sticks != null)
            {
                foreach (var s in sticks)
                {
                    string t = (s.MemoryType ?? "").ToUpperInvariant();
                    if (t.Contains("DDR5")) ddr5 = true;
                    if (t.Contains("LPDDR") || s.IsSolderedOnboard) lpddr = true;
                }
            }
            res.ProfileName = GetProfile(res.Family, ddr5).Name;
            int stickCount = sticks != null ? sticks.Count : 0;

            if (lpddr)
            {
                res.Applicable = false;
                res.NotApplicableReason = "RAM hàn onboard (LPDDR) chia nhiều kênh 16/32-bit trên cùng một cụm chip — không có thanh để tháo. Hãy dùng byte-lane C1..C8 + địa chỉ PFN để khóa trang lỗi (bcdedit {badmemory}).";
            }
            else if (stickCount <= 1)
            {
                res.Applicable = true;
                res.Notes.Add("Máy chỉ cắm 1 thanh RAM → thanh lỗi chính là thanh duy nhất, không cần giải mã kênh.");
            }
            else
            {
                res.Applicable = true;
            }

            var unique = new HashSet<ulong>();
            if (errors != null)
            {
                foreach (var e in errors)
                {
                    if (!e.HasPhysicalAddress) continue;
                    res.ErrorsWithPhysical++;
                    var coord = Decode(e.PhysicalAddress, res.Family, ddr5);
                    res.Mapped.Add(new KeyValuePair<RamErrorRecord, DramCoordinate>(e, coord));
                    ulong line = e.PhysicalAddress & ~0x3FUL;
                    if (unique.Add(line))
                    {
                        res.ChannelCounts[coord.Channel]++;
                        res.RankCounts[coord.Rank]++;
                    }
                }
            }
            res.UniqueAddresses = unique.Count;

            int totalErr = errors != null ? errors.Count : 0;
            if (totalErr == 0)
            {
                res.Verdict = "Không có lỗi RAM → không cần định vị thanh.";
                res.Confidence = "--";
                return res;
            }
            if (res.ErrorsWithPhysical == 0)
            {
                res.Verdict = "Có lỗi nhưng chưa có địa chỉ vật lý (cần chế độ AWE). Khởi động lại app 1 lần sau khi được cấp quyền 'Lock pages in memory' rồi test lại để định vị kênh.";
                res.Confidence = "Không đủ dữ liệu";
                res.ConfidenceColor = "warn";
                return res;
            }

            res.DominantChannel = res.ChannelCounts[0] >= res.ChannelCounts[1] ? 0 : 1;
            res.DominantRank = res.RankCounts[0] >= res.RankCounts[1] ? 0 : 1;
            res.DominantShare = res.UniqueAddresses > 0 ? (double)res.ChannelCounts[res.DominantChannel] / res.UniqueAddresses : 0;

            if (res.UniqueAddresses >= 6 && res.DominantShare >= 0.90) { res.Confidence = "Cao"; res.ConfidenceColor = "ok"; }
            else if (res.UniqueAddresses >= 3 && res.DominantShare >= 0.75) { res.Confidence = "Trung bình"; res.ConfidenceColor = "warn"; }
            else if (res.UniqueAddresses < 3) { res.Confidence = "Thấp (quá ít địa chỉ lỗi)"; res.ConfidenceColor = "warn"; }
            else { res.Confidence = "Thấp (lỗi rải 2 kênh)"; res.ConfidenceColor = "err"; }

            if (sticks != null && stickCount > 1)
            {
                foreach (var s in sticks)
                {
                    if (ParseStickChannel(s) == res.DominantChannel) { res.SuspectStick = s; break; }
                }
                if (res.SuspectStick == null && res.DominantChannel < stickCount)
                    res.SuspectStick = sticks[res.DominantChannel];
            }
            else if (sticks != null && stickCount == 1)
            {
                res.SuspectStick = sticks[0];
            }

            string stickTxt = res.SuspectStick != null
                ? string.Format("{0} ({1} MB {2} · {3} {4})", res.SuspectStick.DeviceLocator, res.SuspectStick.CapacityMB, res.SuspectStick.MemoryType, res.SuspectStick.Manufacturer, res.SuspectStick.PartNumber)
                : ("Thanh thuộc Kênh " + (char)('A' + res.DominantChannel));

            if (!res.Applicable)
            {
                res.Verdict = string.Format("Lỗi tập trung ở Kênh {0} / Rank {1} ({2:0}% địa chỉ). {3}",
                    (char)('A' + res.DominantChannel), res.DominantRank, res.DominantShare * 100, res.NotApplicableReason);
            }
            else if (stickCount <= 1)
            {
                res.Verdict = "🎯 Thanh lỗi: " + stickTxt + string.Format(" · Rank {0} chiếm đa số lỗi ({1}/{2} địa chỉ).", res.DominantRank, res.RankCounts[res.DominantRank], res.UniqueAddresses);
            }
            else if (res.Confidence == "Cao" || res.Confidence == "Trung bình")
            {
                res.Verdict = string.Format("🎯 Thanh nghi lỗi: {0} — {1}/{2} địa chỉ lỗi rơi vào Kênh {3} ({4:0}%), Rank {5}. Độ tin cậy: {6}.",
                    stickTxt, res.ChannelCounts[res.DominantChannel], res.UniqueAddresses, (char)('A' + res.DominantChannel), res.DominantShare * 100, res.DominantRank, res.Confidence);
            }
            else
            {
                res.Verdict = string.Format("⚠ Lỗi rải trên cả 2 kênh (A: {0} · B: {1}) — có thể cả 2 thanh lỗi, lỗi IMC/XMP, hoặc hash kênh của mainboard này khác chuẩn. Hãy tháo test TỪNG THANH để chốt.",
                    res.ChannelCounts[0], res.ChannelCounts[1]);
            }

            res.Notes.Add("Hash XOR kênh/bank của Intel/AMD không được công bố chính thức; app dùng mặt nạ đảo ngược công khai và TỰ KIỂM CHỨNG: lỗi từ 1 thanh phải dồn về 1 kênh. Nếu lỗi rải đều 2 kênh, độ tin cậy được hạ xuống Thấp.");
            if (res.Family == MemControllerFamily.Unknown)
                res.Notes.Add("CPU chưa khớp hồ sơ IMC chi tiết → dùng hồ sơ chung.");
            return res;
        }

        /// <summary>
        /// Live DRAMA-style RDTSC + CLFLUSH Row-Buffer Conflict timing prober.
        /// Measures cycles for same-bank row-miss thrashing vs normal baseline access on actual hardware.
        /// </summary>
        public static RowConflictCalibration ProbeHardwareRowConflict()
        {
            var cal = new RowConflictCalibration();
            if (!NativeMemoryOps.IsNativeAvailable)
            {
                cal.Summary = "Chế độ Fallback chưa hỗ trợ lệnh RDTSC/CLFLUSH trực tiếp.";
                return cal;
            }

            const ulong allocBytes = 4UL * 1024UL * 1024UL;
            using (var blk = AweMemoryManager.AllocateBestAvailable(allocBytes, AweMemoryManager.HasLockMemoryPrivilege))
            {
                if (blk == null || blk.BaseAddress == IntPtr.Zero)
                {
                    cal.Summary = "Không đủ vùng nhớ 4 MB liên tục để đo Row-Buffer conflict.";
                    return cal;
                }

                const ulong iters = 2500;
                // Warm up page table mappings
                NativeMemoryOps.NonTemporalFill64(blk.BaseAddress, allocBytes / 8UL, 0x55AA55AA55AA55AAUL);
                // Baseline: +64 bytes (same DRAM row buffer / adjacent cache line -> low latency)
                ulong minCyc = ulong.MaxValue;
                for (int r = 0; r < 4; r++)
                {
                    ulong c = NativeMemoryOps.MeasurePairConflictCycles(blk.BaseAddress, IntPtr.Add(blk.BaseAddress, 64), iters);
                    if (c > 0 && c < minCyc) minCyc = c;
                }

                ulong maxCyc = minCyc;
                int bestBit = -1;
                for (int bit = 13; bit <= 20; bit++)
                {
                    int off = 1 << bit;
                    if ((ulong)off >= allocBytes) break;
                    ulong c = NativeMemoryOps.MeasurePairConflictCycles(blk.BaseAddress, IntPtr.Add(blk.BaseAddress, off), iters);
                    if (c > maxCyc) { maxCyc = c; bestBit = bit; }
                }

                cal.Supported = minCyc > 0 && minCyc < ulong.MaxValue;
                cal.BaseCycles = (double)minCyc / iters;
                cal.PeakConflictCycles = (double)maxCyc / iters;
                cal.ConflictRatio = cal.BaseCycles > 0 ? (cal.PeakConflictCycles / cal.BaseCycles) : 1.0;
                cal.StrongestBankBit = bestBit;
                cal.Summary = string.Format(
                    "Đo xung đột Row-Buffer RDTSC+CLFLUSH ({0}): Baseline {1:0.0} cyc/pair → Đỉnh xung đột {2:0.0} cyc/pair (hệ số {3:0.00}× tại bước 2^{4} = {5} KB).",
                    blk.IsAwePhysical ? "AWE Physical" : "Virtual",
                    cal.BaseCycles, cal.PeakConflictCycles, cal.ConflictRatio,
                    bestBit > 0 ? bestBit : 13, bestBit > 0 ? ((1 << bestBit) / 1024) : 8);
                return cal;
            }
        }

        /// <summary>Generates demo physical addresses that hash to the given channel (for demo/verification).</summary>
        public static List<ulong> GenerateAddressesOnChannel(MemControllerFamily fam, bool ddr5, int channel, int count, ulong startPa)
        {
            var list = new List<ulong>();
            ulong pa = startPa & ~0xFFFUL;
            int guard = 0;
            while (list.Count < count && guard < 200000)
            {
                if (Decode(pa, fam, ddr5).Channel == channel) list.Add(pa);
                pa += 0x1040UL; // walk across pages & cache lines
                guard++;
            }
            return list;
        }
    }
}
