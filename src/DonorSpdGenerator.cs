using System;
using System.Collections.Generic;
using System.Text;

namespace RamTestPro
{
    public class IcMarkingInfo
    {
        public bool Recognized { get; set; }
        public string RawMarking { get; set; }
        public string DieManufacturer { get; set; }
        public string DramGeneration { get; set; }
        public int DensityGb { get; set; }
        public int DeviceWidthBits { get; set; }
        public int SpeedMTs { get; set; }
        public bool IsLowVoltageDdr3L { get; set; }
        public bool IsSodimm { get; set; }
        public int ChipsOnStick { get; set; }
        public int CalculatedRanks { get; set; }
        public int CalculatedCapacityMB { get; set; }
        public string DieRevisionHint { get; set; }
        public string SummaryText { get; set; }

        public IcMarkingInfo()
        {
            RawMarking = "";
            DieManufacturer = "Unknown";
            DramGeneration = "DDR4";
            DensityGb = 8;
            DeviceWidthBits = 8;
            SpeedMTs = 3200;
            ChipsOnStick = 8;
            CalculatedRanks = 1;
            CalculatedCapacityMB = 8192;
            DieRevisionHint = "--";
            SummaryText = "";
        }
    }

    public class DonorSpdSpec
    {
        public string PresetId { get; set; }
        public string DisplayName { get; set; }
        public string DramGeneration { get; set; }
        public int DensityGb { get; set; }
        public int DeviceWidthBits { get; set; }
        public int Ranks { get; set; }
        public int SpeedMTs { get; set; }
        public bool IsSodimm { get; set; }
        public bool IsDdr3L { get; set; }
        public string DieManufacturer { get; set; }
        public string ModuleManufacturer { get; set; }
        public string PartNumber { get; set; }

        public DonorSpdSpec()
        {
            PresetId = "";
            DisplayName = "";
            DramGeneration = "DDR4";
            DensityGb = 8;
            DeviceWidthBits = 8;
            Ranks = 1;
            SpeedMTs = 3200;
            DieManufacturer = "Samsung";
            ModuleManufacturer = "Kingston";
            PartNumber = "TP-RESCUE-SPD";
        }

        public override string ToString()
        {
            return DisplayName;
        }
    }

    /// <summary>
    /// Bộ giải mã chữ in trên lưng chip IC (Samsung / SK Hynix / Micron / Nanya / CXMT),
    /// tổng hợp Firmware SPD JEDEC chuẩn CRC-16 cho RAM chết / lỗi trắng SPD không lên hình,
    /// và bảng tham chiếu chân VOM đo chập nguồn No-POST.
    /// </summary>
    public static class DonorSpdGenerator
    {
        public static List<DonorSpdSpec> GetPresets()
        {
            var list = new List<DonorSpdSpec>();
            list.Add(new DonorSpdSpec { PresetId = "D3_4G_1R8_1600", DisplayName = "DDR3L-1600 · 4GB (1Rx8 · 8 chip 4Gb) — PC UDIMM", DramGeneration = "DDR3", DensityGb = 4, DeviceWidthBits = 8, Ranks = 1, SpeedMTs = 1600, IsDdr3L = true, IsSodimm = false, DieManufacturer = "SK Hynix", ModuleManufacturer = "Kingston", PartNumber = "TP-D3L4G1R8-1600" });
            list.Add(new DonorSpdSpec { PresetId = "D3_8G_2R8_1600", DisplayName = "DDR3L-1600 · 8GB (2Rx8 · 16 chip 4Gb) — PC UDIMM", DramGeneration = "DDR3", DensityGb = 4, DeviceWidthBits = 8, Ranks = 2, SpeedMTs = 1600, IsDdr3L = true, IsSodimm = false, DieManufacturer = "Micron", ModuleManufacturer = "Crucial", PartNumber = "TP-D3L8G2R8-1600" });
            list.Add(new DonorSpdSpec { PresetId = "D3_8G_2R8_SO", DisplayName = "DDR3L-1600 · 8GB (2Rx8 · 16 chip 4Gb) — Laptop SO-DIMM", DramGeneration = "DDR3", DensityGb = 4, DeviceWidthBits = 8, Ranks = 2, SpeedMTs = 1600, IsDdr3L = true, IsSodimm = true, DieManufacturer = "Samsung", ModuleManufacturer = "Samsung", PartNumber = "M471B1G73EB0-YK0" });

            list.Add(new DonorSpdSpec { PresetId = "D4_8G_1R16_2666", DisplayName = "DDR4-2666 · 8GB (1Rx16 · 4 chip 16Gb) — PC/Laptop", DramGeneration = "DDR4", DensityGb = 16, DeviceWidthBits = 16, Ranks = 1, SpeedMTs = 2666, IsSodimm = false, DieManufacturer = "Samsung", ModuleManufacturer = "Samsung", PartNumber = "M378A1G44AB0-CTD" });
            list.Add(new DonorSpdSpec { PresetId = "D4_8G_1R8_2666", DisplayName = "DDR4-2666 · 8GB (1Rx8 · 8 chip 8Gb) — PC UDIMM", DramGeneration = "DDR4", DensityGb = 8, DeviceWidthBits = 8, Ranks = 1, SpeedMTs = 2666, IsSodimm = false, DieManufacturer = "SK Hynix", ModuleManufacturer = "Kingston", PartNumber = "KVR26N19S8/8" });
            list.Add(new DonorSpdSpec { PresetId = "D4_8G_1R8_3200", DisplayName = "DDR4-3200 · 8GB (1Rx8 · 8 chip 8Gb) — PC UDIMM", DramGeneration = "DDR4", DensityGb = 8, DeviceWidthBits = 8, Ranks = 1, SpeedMTs = 3200, IsSodimm = false, DieManufacturer = "Samsung", ModuleManufacturer = "Kingston", PartNumber = "KF432C16BB/8" });
            list.Add(new DonorSpdSpec { PresetId = "D4_8G_1R8_3200_SO", DisplayName = "DDR4-3200 · 8GB (1Rx8 · 8 chip 8Gb) — Laptop SO-DIMM", DramGeneration = "DDR4", DensityGb = 8, DeviceWidthBits = 8, Ranks = 1, SpeedMTs = 3200, IsSodimm = true, DieManufacturer = "Micron", ModuleManufacturer = "Crucial", PartNumber = "CT8G4SFRA32A" });
            list.Add(new DonorSpdSpec { PresetId = "D4_16G_2R8_3200", DisplayName = "DDR4-3200 · 16GB (2Rx8 · 16 chip 8Gb) — PC UDIMM", DramGeneration = "DDR4", DensityGb = 8, DeviceWidthBits = 8, Ranks = 2, SpeedMTs = 3200, IsSodimm = false, DieManufacturer = "SK Hynix", ModuleManufacturer = "Kingston", PartNumber = "KF432C16BB1/16" });
            list.Add(new DonorSpdSpec { PresetId = "D4_16G_1R8_3200", DisplayName = "DDR4-3200 · 16GB (1Rx8 · 8 chip 16Gb) — PC UDIMM", DramGeneration = "DDR4", DensityGb = 16, DeviceWidthBits = 8, Ranks = 1, SpeedMTs = 3200, IsSodimm = false, DieManufacturer = "Samsung", ModuleManufacturer = "Samsung", PartNumber = "M378A2G43AB3-CWE" });

            list.Add(new DonorSpdSpec { PresetId = "D5_16G_1R8_4800", DisplayName = "DDR5-4800 · 16GB (1Rx8 · 8 chip 16Gb) — PC UDIMM", DramGeneration = "DDR5", DensityGb = 16, DeviceWidthBits = 8, Ranks = 1, SpeedMTs = 4800, IsSodimm = false, DieManufacturer = "SK Hynix", ModuleManufacturer = "Kingston", PartNumber = "KVR48U40BS8-16" });
            list.Add(new DonorSpdSpec { PresetId = "D5_16G_1R8_5600", DisplayName = "DDR5-5600 · 16GB (1Rx8 · 8 chip 16Gb) — PC UDIMM", DramGeneration = "DDR5", DensityGb = 16, DeviceWidthBits = 8, Ranks = 1, SpeedMTs = 5600, IsSodimm = false, DieManufacturer = "SK Hynix", ModuleManufacturer = "Kingston", PartNumber = "KF556C40BB-16" });
            list.Add(new DonorSpdSpec { PresetId = "D5_24G_1R8_5600", DisplayName = "DDR5-5600 · 24GB (1Rx8 · 8 chip 24Gb) — PC UDIMM", DramGeneration = "DDR5", DensityGb = 24, DeviceWidthBits = 8, Ranks = 1, SpeedMTs = 5600, IsSodimm = false, DieManufacturer = "Micron", ModuleManufacturer = "Crucial", PartNumber = "CT24G56C46U5" });
            return list;
        }

        public static IcMarkingInfo DecodeIcMarking(string marking, int chipCountOnStick, bool isSodimm)
        {
            var info = new IcMarkingInfo();
            info.IsSodimm = isSodimm;
            info.ChipsOnStick = chipCountOnStick > 0 ? chipCountOnStick : 8;
            string raw = (marking ?? "").Trim().ToUpperInvariant().Replace(" ", "").Replace("_", "");
            info.RawMarking = raw;
            if (string.IsNullOrEmpty(raw) || raw.Length < 4)
            {
                info.SummaryText = "Nhập mã in trên lưng chip DRAM (VD: K4A8G085WC-BCTD, H5AN8G8NCJR-XNC, H5CG48AGBDX018, D9ZFW, MT40A1G8SA-062E).";
                return info;
            }

            // Strip trailing hyphen for parsing while keeping suffix clues
            if (raw.StartsWith("K4"))
                DecodeSamsung(raw, info);
            else if (raw.StartsWith("H5"))
                DecodeHynix(raw, info);
            else if (raw.StartsWith("MT") || raw.StartsWith("D9") || raw.StartsWith("D8"))
                DecodeMicron(raw, info);
            else if (raw.StartsWith("NT5") || raw.StartsWith("NT6"))
                DecodeNanya(raw, info);
            else if (raw.StartsWith("CXD"))
                DecodeCxmt(raw, info);

            FinalizeIcGeometry(info);
            return info;
        }

        private static void DecodeSamsung(string s, IcMarkingInfo info)
        {
            info.DieManufacturer = "Samsung";
            if (s.StartsWith("K4B"))
            {
                info.Recognized = true;
                info.DramGeneration = "DDR3";
                info.DensityGb = s.Contains("8G") ? 8 : (s.Contains("4G") ? 4 : (s.Contains("2G") ? 2 : 4));
                info.DeviceWidthBits = s.Contains("16") ? 16 : (s.Contains("04") ? 4 : 8);
                info.IsLowVoltageDdr3L = s.Contains("BY") || s.Contains("BH");
                if (s.Contains("MA")) info.SpeedMTs = 1866;
                else if (s.Contains("H9")) info.SpeedMTs = 1333;
                else info.SpeedMTs = 1600;
                info.DieRevisionHint = info.IsLowVoltageDdr3L ? "DDR3L 1.35V" : "DDR3 1.50V";
            }
            else if (s.StartsWith("K4A"))
            {
                info.Recognized = true;
                info.DramGeneration = "DDR4";
                info.DensityGb = s.Contains("BG") ? 32 : (s.Contains("AG") ? 16 : (s.Contains("8G") ? 8 : (s.Contains("4G") ? 4 : 8)));
                info.DeviceWidthBits = s.Contains("16") ? 16 : (s.Contains("04") ? 4 : 8);
                if (s.Contains("WE") || s.Contains("CWE") || s.Contains("WEC")) info.SpeedMTs = 3200;
                else if (s.Contains("TD")) info.SpeedMTs = 2666;
                else if (s.Contains("RC")) info.SpeedMTs = 2400;
                else if (s.Contains("PB")) info.SpeedMTs = 2133;
                else info.SpeedMTs = 3200;
                if (s.Contains("5WC") || s.Contains("5BC")) info.DieRevisionHint = "Samsung C-Die";
                else if (s.Contains("5WB") || s.Contains("5BB")) info.DieRevisionHint = "Samsung B-Die";
                else if (s.Contains("5WD") || s.Contains("5WE")) info.DieRevisionHint = "Samsung D/E-Die";
            }
            else if (s.StartsWith("K4R") || s.StartsWith("K3K"))
            {
                info.Recognized = true;
                info.DramGeneration = "DDR5";
                info.DensityGb = s.Contains("BG") ? 32 : (s.Contains("CG") ? 24 : 16);
                info.DeviceWidthBits = s.Contains("16") ? 16 : 8;
                if (s.Contains("WM") || s.Contains("XK")) info.SpeedMTs = 5600;
                else if (s.Contains("TK")) info.SpeedMTs = 5200;
                else info.SpeedMTs = 4800;
                info.DieRevisionHint = "Samsung DDR5 Die";
            }
        }

        private static void DecodeHynix(string s, IcMarkingInfo info)
        {
            info.DieManufacturer = "SK Hynix";
            if (s.StartsWith("H5TC") || s.StartsWith("H5TQ"))
            {
                info.Recognized = true;
                info.DramGeneration = "DDR3";
                info.IsLowVoltageDdr3L = s.StartsWith("H5TC");
                info.DensityGb = s.Contains("8G") ? 8 : (s.Contains("4G") ? 4 : (s.Contains("2G") ? 2 : 4));
                info.DeviceWidthBits = (s.Length > 6 && s[6] == '6') || s.Contains("G6") || s.Contains("16") ? 16 : 8;
                if (s.Contains("RD")) info.SpeedMTs = 1866;
                else if (s.Contains("H9")) info.SpeedMTs = 1333;
                else info.SpeedMTs = 1600;
                info.DieRevisionHint = info.IsLowVoltageDdr3L ? "Hynix DDR3L 1.35V" : "Hynix DDR3 1.50V";
            }
            else if (s.StartsWith("H5AN"))
            {
                info.Recognized = true;
                info.DramGeneration = "DDR4";
                info.DensityGb = s.Contains("AG") ? 16 : (s.Contains("8G") ? 8 : (s.Contains("4G") ? 4 : 8));
                info.DeviceWidthBits = s.Contains("6N") || s.Contains("6M") || s.Contains("16") ? 16 : (s.Contains("4N") ? 4 : 8);
                if (s.Contains("XN") || s.Contains("3200")) info.SpeedMTs = 3200;
                else if (s.Contains("VK") || s.Contains("2666")) info.SpeedMTs = 2666;
                else if (s.Contains("UH") || s.Contains("2400")) info.SpeedMTs = 2400;
                else if (s.Contains("TF") || s.Contains("2133")) info.SpeedMTs = 2133;
                else info.SpeedMTs = 3200;
                if (s.Contains("CJR")) info.DieRevisionHint = "Hynix CJR";
                else if (s.Contains("DJR")) info.DieRevisionHint = "Hynix DJR";
                else if (s.Contains("JJR")) info.DieRevisionHint = "Hynix JJR";
                else if (s.Contains("AFR")) info.DieRevisionHint = "Hynix AFR";
                else if (s.Contains("MFR") || s.Contains("MJR")) info.DieRevisionHint = "Hynix MFR/MJR";
            }
            else if (s.StartsWith("H5CG"))
            {
                info.Recognized = true;
                info.DramGeneration = "DDR5";
                info.DensityGb = s.Contains("D8") || s.Contains("56") || s.Contains("24G") ? 24 : 16;
                info.DeviceWidthBits = s.Contains("46") || s.Contains("56") ? 16 : 8;
                if (s.Contains("018") || s.Contains("021") || s.Contains("5600")) info.SpeedMTs = 5600;
                else if (s.Contains("016") || s.Contains("5200")) info.SpeedMTs = 5200;
                else info.SpeedMTs = 4800;
                info.DieRevisionHint = s.Contains("AGB") ? "Hynix A-Die (DDR5)" : (s.Contains("MEB") ? "Hynix M-Die (DDR5)" : "Hynix DDR5");
            }
        }

        private static void DecodeMicron(string s, IcMarkingInfo info)
        {
            info.DieManufacturer = "Micron";
            // Common FBGA 5-char stamp codes used on Micron / Crucial / Kingston ICs
            if (s.StartsWith("D9") || s.StartsWith("D8"))
            {
                info.Recognized = true;
                if (s.StartsWith("D8"))
                {
                    info.DramGeneration = "DDR5";
                    info.DensityGb = (s.Contains("BWW") || s.Contains("DDZ")) ? 16 : 16;
                    info.DeviceWidthBits = 8;
                    info.SpeedMTs = (s.Contains("BWW") || s.Contains("DDZ")) ? 5600 : 4800;
                    info.DieRevisionHint = "Micron FBGA " + s;
                    return;
                }
                if (s.Contains("TBH") || s.Contains("PTQ") || s.Contains("QBJ") || s.Contains("SHD"))
                {
                    info.DramGeneration = "DDR3";
                    info.IsLowVoltageDdr3L = true;
                    info.DensityGb = 4;
                    info.DeviceWidthBits = 8;
                    info.SpeedMTs = 1600;
                }
                else
                {
                    info.DramGeneration = "DDR4";
                    info.DensityGb = (s.Contains("XPF") || s.Contains("XPB")) ? 16 : 8;
                    info.DeviceWidthBits = 8;
                    info.SpeedMTs = (s.Contains("ZFW") || s.Contains("WQV") || s.Contains("XPF")) ? 3200 : (s.Contains("WFL") ? 2666 : 2400);
                }
                info.DieRevisionHint = "Micron FBGA " + s;
                return;
            }

            if (s.StartsWith("MT41K") || s.StartsWith("MT41J"))
            {
                info.Recognized = true;
                info.DramGeneration = "DDR3";
                info.IsLowVoltageDdr3L = s.StartsWith("MT41K");
                info.DeviceWidthBits = s.Contains("M16") ? 16 : 8;
                info.DensityGb = s.Contains("1G8") ? 8 : (s.Contains("512M8") || s.Contains("256M16") ? 4 : 2);
                info.SpeedMTs = s.Contains("107") ? 1866 : (s.Contains("15E") ? 1333 : 1600);
                info.DieRevisionHint = "Micron " + (info.IsLowVoltageDdr3L ? "DDR3L" : "DDR3");
            }
            else if (s.StartsWith("MT40A"))
            {
                info.Recognized = true;
                info.DramGeneration = "DDR4";
                info.DeviceWidthBits = s.Contains("M16") || s.Contains("G16") ? 16 : 8;
                info.DensityGb = (s.Contains("2G8") || s.Contains("1G16")) ? 16 : (s.Contains("512M8") ? 4 : 8);
                info.SpeedMTs = s.Contains("062") ? 3200 : (s.Contains("075") ? 2666 : (s.Contains("083") ? 2400 : 2133));
                info.DieRevisionHint = "Micron DDR4 Rev.E/B";
            }
            else if (s.StartsWith("MT60B"))
            {
                info.Recognized = true;
                info.DramGeneration = "DDR5";
                info.DeviceWidthBits = s.Contains("G16") ? 16 : 8;
                info.DensityGb = s.Contains("3G8") ? 24 : 16;
                info.SpeedMTs = s.Contains("56") ? 5600 : (s.Contains("52") ? 5200 : 4800);
                info.DieRevisionHint = "Micron DDR5 Die";
            }
        }

        private static void DecodeNanya(string s, IcMarkingInfo info)
        {
            info.DieManufacturer = "Nanya";
            info.Recognized = true;
            if (s.StartsWith("NT5CC") || s.StartsWith("NT5CB"))
            {
                info.DramGeneration = "DDR3";
                info.IsLowVoltageDdr3L = s.StartsWith("NT5CC");
                info.DensityGb = s.Contains("512M") ? 4 : 2;
                info.DeviceWidthBits = s.Contains("16") ? 16 : 8;
                info.SpeedMTs = 1600;
            }
            else if (s.StartsWith("NT6"))
            {
                info.DramGeneration = "DDR5";
                info.DensityGb = 16;
                info.DeviceWidthBits = s.Contains("16") ? 16 : 8;
                info.SpeedMTs = 4800;
            }
            else
            {
                info.DramGeneration = "DDR4";
                info.DensityGb = s.Contains("2G") ? 16 : 8;
                info.DeviceWidthBits = s.Contains("16") ? 16 : 8;
                info.SpeedMTs = s.Contains("32") || s.Contains("WE") ? 3200 : 2666;
            }
            info.DieRevisionHint = "Nanya Die";
        }

        private static void DecodeCxmt(string s, IcMarkingInfo info)
        {
            info.DieManufacturer = "CXMT";
            info.Recognized = true;
            info.DramGeneration = s.StartsWith("CXDB5") ? "DDR5" : "DDR4";
            info.DensityGb = info.DramGeneration == "DDR5" ? 16 : (s.Contains("16G") || s.Contains("A2") ? 16 : 8);
            info.DeviceWidthBits = s.Contains("16") ? 16 : 8;
            info.SpeedMTs = info.DramGeneration == "DDR5" ? 4800 : (s.Contains("32") ? 3200 : 2666);
            info.DieRevisionHint = "CXMT (ChangXin)";
        }

        private static void FinalizeIcGeometry(IcMarkingInfo info)
        {
            int perRank = Math.Max(4, 64 / Math.Max(4, info.DeviceWidthBits));
            int ranks = Math.Max(1, info.ChipsOnStick / perRank);
            info.CalculatedRanks = ranks;
            info.CalculatedCapacityMB = (info.DensityGb * 1024 / 8) * info.ChipsOnStick;

            if (!info.Recognized)
            {
                info.SummaryText = string.Format("Chưa khớp tự động mã '{0}'. Có thể chọn cấu hình ở danh sách Preset bên dưới để sinh file SPD JEDEC chuẩn.", info.RawMarking);
                return;
            }

            info.SummaryText = string.Format(
                "Hãng Die: {0} ({1}) | Thế hệ: {2}{3} | Chip: {4}Gb x{5} | Tốc độ: {6} MT/s\r\nCấu hình theo {7} chip trên thanh: {8:0.##} GB ({9}Rx{5}) — {10}",
                info.DieManufacturer,
                info.DieRevisionHint,
                info.DramGeneration,
                info.IsLowVoltageDdr3L ? "L" : "",
                info.DensityGb,
                info.DeviceWidthBits,
                info.SpeedMTs,
                info.ChipsOnStick,
                info.CalculatedCapacityMB / 1024.0,
                info.CalculatedRanks,
                info.IsSodimm ? "SO-DIMM Laptop" : "UDIMM PC");
        }

        public static DonorSpdSpec ToDonorSpec(IcMarkingInfo info, string moduleMfg)
        {
            var spec = new DonorSpdSpec();
            spec.PresetId = "IC_DECODED";
            spec.DramGeneration = info.DramGeneration;
            spec.DensityGb = info.DensityGb;
            spec.DeviceWidthBits = info.DeviceWidthBits;
            spec.Ranks = Math.Max(1, info.CalculatedRanks);
            spec.SpeedMTs = info.SpeedMTs;
            spec.IsSodimm = info.IsSodimm;
            spec.IsDdr3L = info.IsLowVoltageDdr3L;
            spec.DieManufacturer = info.DieManufacturer;
            spec.ModuleManufacturer = string.IsNullOrEmpty(moduleMfg) ? info.DieManufacturer : moduleMfg;
            spec.PartNumber = string.Format("TP-{0}{1}G-{2}",
                info.DramGeneration,
                Math.Max(1, info.CalculatedCapacityMB / 1024),
                info.SpeedMTs);
            spec.DisplayName = string.Format("{0}-{1} {2:0.##}GB ({3}Rx{4})",
                info.DramGeneration, info.SpeedMTs, info.CalculatedCapacityMB / 1024.0, spec.Ranks, spec.DeviceWidthBits);
            return spec;
        }

        public static byte[] BuildJedecSpd(DonorSpdSpec spec)
        {
            if (spec == null) spec = new DonorSpdSpec();
            if (spec.DramGeneration == "DDR3") return BuildDdr3Spd(spec);
            if (spec.DramGeneration == "DDR5") return BuildDdr5Spd(spec);
            return BuildDdr4Spd(spec);
        }

        private static byte[] BuildDdr3Spd(DonorSpdSpec s)
        {
            byte[] b = new byte[256];
            b[0] = 0x92; // Serial size 256B, CRC covers 0..116
            b[1] = 0x13; // SPD rev 1.3
            b[2] = 0x0B; // DDR3 SDRAM
            b[3] = (byte)(s.IsSodimm ? 0x03 : 0x02);

            int densCode = s.DensityGb >= 16 ? 6 : (s.DensityGb >= 8 ? 5 : (s.DensityGb >= 4 ? 4 : 3));
            b[4] = (byte)(densCode & 0x0F); // 8 internal banks (bits 6:4 = 0)
            b[5] = (byte)(s.DensityGb >= 8 ? 0x21 : (s.DensityGb >= 4 ? 0x19 : 0x11)); // Row/Col addressing
            b[6] = (byte)(s.IsDdr3L ? 0x02 : 0x00); // 1.35V + 1.5V vs 1.5V only

            int widthBitsCode = s.DeviceWidthBits == 16 ? 2 : (s.DeviceWidthBits == 4 ? 0 : 1);
            b[7] = (byte)(((Math.Max(1, s.Ranks) - 1) << 3) | widthBitsCode);
            b[8] = 0x03; // 64-bit primary bus, non-ECC
            b[9] = 0x11; // FTB 1/1 = 1ps
            b[10] = 0x01; // MTB numerator = 1
            b[11] = 0x08; // MTB denominator = 8 -> 0.125 ns

            // Standard safe JEDEC DDR3 timings using MTB=0.125ns
            int tckMtb = s.SpeedMTs <= 1333 ? 12 : (s.SpeedMTs <= 1600 ? 10 : 9);
            b[12] = (byte)tckMtb;
            b[14] = 0xFE; b[15] = 0x01; // CAS 5..12+ supported

            int taaMtb = 110;  // 13.75ns
            int trcdMtb = 110; // 13.75ns
            int trpMtb = 110;  // 13.75ns
            int trasMtb = 280; // 35.00ns
            int trcMtb = 390;  // 48.75ns (= tRAS + tRP)
            int trfcMtb = s.DensityGb >= 8 ? 2800 : (s.DensityGb >= 4 ? 2080 : 1280); // 350 / 260 / 160 ns

            b[16] = (byte)taaMtb;
            b[17] = 0x78; // tWRmin = 15.0ns (120 MTB)
            b[18] = (byte)trcdMtb;
            b[19] = 0x30; // tRRDmin = 6.0ns (48 MTB)
            b[20] = (byte)trpMtb;
            b[21] = (byte)(((trcMtb >> 4) & 0xF0) | ((trasMtb >> 8) & 0x0F));
            b[22] = (byte)(trasMtb & 0xFF);
            b[23] = (byte)(trcMtb & 0xFF);
            b[24] = (byte)(trfcMtb & 0xFF);
            b[25] = (byte)((trfcMtb >> 8) & 0xFF);
            b[26] = 0x3C; // tWTR = 7.5ns
            b[27] = 0x3C; // tRTP = 7.5ns
            b[28] = 0x01; b[29] = 0x40; // tFAW = 40ns (320 MTB)
            b[30] = 0x83; // RZQ + DLL-Off supported
            b[31] = 0x01; // Extended temp range 0-95C

            byte mCont, mId, dCont, dId;
            GetJedecMfgBytes(s.ModuleManufacturer, out mCont, out mId);
            GetJedecMfgBytes(s.DieManufacturer, out dCont, out dId);
            b[117] = mCont; b[118] = mId;
            b[119] = 0x01; // Mfg loc
            b[120] = 0x26; b[121] = 0x50; // Year 2026 Week 50
            b[122] = 0x54; b[123] = 0x50; b[124] = 0x27; b[125] = 0x00; // Serial TP2700

            WriteAsciiPadded(b, 128, 18, s.PartNumber);
            b[146] = 0x00; b[147] = 0x00;
            b[148] = dCont; b[149] = dId;

            ushort c0 = SpdAnalyzer.ComputeCrc16(b, 0, 117);
            b[126] = (byte)(c0 & 0xFF);
            b[127] = (byte)((c0 >> 8) & 0xFF);
            return b;
        }

        private static byte[] BuildDdr4Spd(DonorSpdSpec s)
        {
            byte[] b = new byte[512];
            b[0] = 0x23; // 512 bytes total, 256 used in Base+Mfg
            b[1] = 0x11; // SPD rev 1.1
            b[2] = 0x0C; // DDR4 SDRAM
            b[3] = (byte)(s.IsSodimm ? 0x03 : 0x02);

            int densCode = s.DensityGb >= 16 ? 6 : (s.DensityGb >= 8 ? 5 : 4);
            int bgBits = s.DeviceWidthBits == 16 ? 0x40 : 0x80; // 2 BG (x16) or 4 BG (x8)
            b[4] = (byte)(bgBits | (densCode & 0x0F));
            b[5] = (byte)(s.DensityGb >= 16 ? 0x29 : (s.DensityGb >= 8 ? 0x21 : 0x19));
            b[6] = 0x00; // Monolithic
            b[7] = 0x08; b[8] = 0x00; b[9] = 0x60; // MAC + PPR
            b[11] = 0x03; // 1.2V operable + endurant

            int widthBitsCode = s.DeviceWidthBits == 16 ? 2 : (s.DeviceWidthBits == 4 ? 0 : 1);
            b[12] = (byte)(((Math.Max(1, s.Ranks) - 1) << 3) | widthBitsCode);
            b[13] = 0x03; // 64-bit bus, non-ECC
            b[17] = 0x00; // MTB = 0.125ns, FTB = 0.001ns

            int tckMtb = 5;
            sbyte tckFtb = 0;
            if (s.SpeedMTs <= 2133) { tckMtb = 8; tckFtb = -62; b[20] = 0xF8; b[21] = 0xFF; b[22] = 0x01; }
            else if (s.SpeedMTs <= 2400) { tckMtb = 7; tckFtb = -42; b[20] = 0xF8; b[21] = 0xFF; b[22] = 0x0F; }
            else if (s.SpeedMTs <= 2666) { tckMtb = 6; tckFtb = 0; b[20] = 0xF8; b[21] = 0xFF; b[22] = 0x3F; }
            else { tckMtb = 5; tckFtb = 0; b[20] = 0xF8; b[21] = 0xFF; b[22] = 0xFF; b[23] = 0x03; } // 3200 MT/s

            b[18] = (byte)tckMtb;
            b[19] = 0x0C; // tCKmax = 1.5ns (12 * 0.125ns -> DDR4-1333 min)
            b[125] = unchecked((byte)tckFtb);

            // Standard safe JEDEC 13.75ns (2133=15, 2400=17, 2666=19, 3200=22) or 14.00ns
            int taaMtb = 110;  // 13.75ns
            int trcdMtb = 110; // 13.75ns
            int trpMtb = 110;  // 13.75ns
            int trasMtb = 256; // 32.00ns
            int trcMtb = 366;  // 45.75ns (= tRAS + tRP)
            int trfc1Mtb = s.DensityGb >= 16 ? 4400 : (s.DensityGb >= 8 ? 2800 : 2080); // 550 / 350 / 260 ns
            int trfc2Mtb = s.DensityGb >= 16 ? 2800 : (s.DensityGb >= 8 ? 2080 : 1280); // 350 / 260 / 160 ns
            int trfc4Mtb = s.DensityGb >= 16 ? 2080 : (s.DensityGb >= 8 ? 1280 : 880);  // 260 / 160 / 110 ns

            b[24] = (byte)taaMtb;
            b[25] = (byte)trcdMtb;
            b[26] = (byte)trpMtb;
            b[27] = (byte)(((trcMtb >> 4) & 0xF0) | ((trasMtb >> 8) & 0x0F));
            b[28] = (byte)(trasMtb & 0xFF);
            b[29] = (byte)(trcMtb & 0xFF);
            b[30] = (byte)(trfc1Mtb & 0xFF); b[31] = (byte)((trfc1Mtb >> 8) & 0xFF);
            b[32] = (byte)(trfc2Mtb & 0xFF); b[33] = (byte)((trfc2Mtb >> 8) & 0xFF);
            b[34] = (byte)(trfc4Mtb & 0xFF); b[35] = (byte)((trfc4Mtb >> 8) & 0xFF);
            b[36] = 0x01; b[37] = 0x10; // tFAW = 34ns (272 MTB)
            b[38] = 0x28; // tRRD_S = 5.0ns
            b[39] = 0x30; // tRRD_L = 6.0ns
            b[40] = 0x28; // tCCD_L = 5.0ns
            b[41] = 0x00; b[42] = 0x78; // tWR = 15.0ns

            // Minimal Address Mapping for Standard UDIMM/SODIMM (Block 1: 128..253)
            b[128] = 0x11; // Module nominal height 31.25mm
            b[129] = 0x11; // Max thickness
            b[130] = 0x00; // Ref raw card A0
            b[131] = (byte)(s.Ranks >= 2 ? 0x01 : 0x00); // Rank1 mirrored off/standard

            byte mCont, mId, dCont, dId;
            GetJedecMfgBytes(s.ModuleManufacturer, out mCont, out mId);
            GetJedecMfgBytes(s.DieManufacturer, out dCont, out dId);
            b[320] = mCont; b[321] = mId;
            b[322] = 0x01; // Location
            b[323] = 0x26; b[324] = 0x50; // Year 2026 Week 50
            b[325] = 0x54; b[326] = 0x50; b[327] = 0x27; b[328] = 0x00; // Serial TP2700
            WriteAsciiPadded(b, 329, 20, s.PartNumber);
            b[349] = 0x00;
            b[350] = dCont; b[351] = dId;

            ushort c0 = SpdAnalyzer.ComputeCrc16(b, 0, 126);
            b[126] = (byte)(c0 & 0xFF);
            b[127] = (byte)((c0 >> 8) & 0xFF);

            ushort c1 = SpdAnalyzer.ComputeCrc16(b, 128, 126);
            b[254] = (byte)(c1 & 0xFF);
            b[255] = (byte)((c1 >> 8) & 0xFF);
            return b;
        }

        private static byte[] BuildDdr5Spd(DonorSpdSpec s)
        {
            byte[] b = new byte[1024];
            b[0] = 0x30; // Beta / 1024 bytes used
            b[1] = 0x10; // SPD5118 rev 1.0
            b[2] = 0x12; // DDR5 SDRAM
            b[3] = (byte)(s.IsSodimm ? 0x03 : 0x02);

            int densCode = s.DensityGb >= 32 ? 6 : (s.DensityGb >= 24 ? 5 : 4); // 4=16Gb, 5=24Gb, 6=32Gb
            b[4] = (byte)(densCode & 0x1F);
            b[5] = (byte)(s.DensityGb >= 24 ? 0x20 : 0x00); // Rows=16/17, Cols=10
            int widthCode = s.DeviceWidthBits == 16 ? 2 : (s.DeviceWidthBits == 4 ? 0 : 1);
            b[6] = (byte)(widthCode << 5);
            b[7] = 0x62; // 8 bank groups x 4 banks/group (32 banks total)
            b[16] = 0x00; // VDD 1.1V

            int tckPs = s.SpeedMTs >= 6000 ? 333 : (s.SpeedMTs >= 5600 ? 357 : (s.SpeedMTs >= 5200 ? 384 : 416));
            WriteUInt16Le(b, 20, tckPs);
            WriteUInt16Le(b, 22, 1010); // tCKmax = 1.010ns (~2000 MT/s floor)
            WriteUInt16Le(b, 30, 16000); // tAA = 16.0ns (CL39@4800 / CL45@5600)
            WriteUInt16Le(b, 32, 16000); // tRCD = 16.0ns
            WriteUInt16Le(b, 34, 16000); // tRP = 16.0ns
            WriteUInt16Le(b, 36, 32000); // tRAS = 32.0ns
            WriteUInt16Le(b, 38, 48000); // tRC = 48.0ns (= tRAS + tRP)
            WriteUInt16Le(b, 40, 30000); // tWR = 30.0ns
            int trfcNs = s.DensityGb >= 24 ? 410 : 295;
            WriteUInt16Le(b, 42, trfcNs); // tRFC1 in ns
            WriteUInt16Le(b, 44, trfcNs == 410 ? 220 : 160); // tRFC2
            WriteUInt16Le(b, 46, trfcNs == 410 ? 190 : 130); // tRFCsb

            // SPD5118 Hub + PMIC ID placeholders (standard JEDEC)
            b[198] = 0x80; b[199] = 0xB3; // SPD5118 Hub (Montage)
            b[202] = 0x80; b[203] = 0xB3; // PMIC0
            b[234] = (byte)((Math.Max(1, s.Ranks) - 1) << 3);
            b[235] = 0x22; // 2 channels/DIMM x 32-bit/ch = 64-bit total

            ushort c0 = SpdAnalyzer.ComputeCrc16(b, 0, 510);
            b[510] = (byte)(c0 & 0xFF);
            b[511] = (byte)((c0 >> 8) & 0xFF);

            byte mCont, mId, dCont, dId;
            GetJedecMfgBytes(s.ModuleManufacturer, out mCont, out mId);
            GetJedecMfgBytes(s.DieManufacturer, out dCont, out dId);
            b[512] = mCont; b[513] = mId;
            b[514] = 0x01; // Location
            b[515] = 0x26; b[516] = 0x50; // Year 2026 Week 50
            b[517] = 0x54; b[518] = 0x50; b[519] = 0x27; b[520] = 0x00; // Serial
            WriteAsciiPadded(b, 521, 30, s.PartNumber);
            b[551] = 0x00;
            b[552] = dCont; b[553] = dId;
            return b;
        }

        private static void WriteUInt16Le(byte[] buf, int off, int val)
        {
            buf[off] = (byte)(val & 0xFF);
            buf[off + 1] = (byte)((val >> 8) & 0xFF);
        }

        private static void WriteAsciiPadded(byte[] buf, int off, int len, string text)
        {
            string s = string.IsNullOrEmpty(text) ? "TP-DONOR-SPD" : text.Trim();
            for (int i = 0; i < len; i++)
                buf[off + i] = i < s.Length ? (byte)s[i] : (byte)0x20;
        }

        private static void GetJedecMfgBytes(string name, out byte contByte, out byte idByte)
        {
            string n = (name ?? "").ToUpperInvariant();
            if (n.Contains("SAMSUNG")) { contByte = 0x80; idByte = 0xCE; return; }
            if (n.Contains("HYNIX") || n.Contains("HYUNDAI")) { contByte = 0x80; idByte = 0xAD; return; }
            if (n.Contains("MICRON")) { contByte = 0x80; idByte = 0x2C; return; }
            if (n.Contains("NANYA")) { contByte = 0x83; idByte = 0x0B; return; }
            if (n.Contains("CRUCIAL")) { contByte = 0x85; idByte = 0x9B; return; }
            if (n.Contains("CORSAIR")) { contByte = 0x02; idByte = 0x9E; return; }
            if (n.Contains("GSKILL") || n.Contains("G.SKILL")) { contByte = 0x04; idByte = 0xCD; return; }
            if (n.Contains("ADATA")) { contByte = 0x04; idByte = 0xCB; return; }
            if (n.Contains("TEAM")) { contByte = 0x04; idByte = 0xEF; return; }
            if (n.Contains("CXMT") || n.Contains("CHANGXIN")) { contByte = 0x89; idByte = 0x9B; return; }
            // Default Kingston
            contByte = 0x01; idByte = 0x98;
        }

        public static string GetNoPostDiagnosticGuide(string generation)
        {
            var sb = new StringBuilder();
            string g = (generation ?? "DDR4").ToUpperInvariant();
            if (g == "DDR3")
            {
                sb.AppendLine("=== SƠ ĐỒ ĐO VOM CỨU RAM DDR3 KHÔNG LÊN HÌNH (NO-POST · 240-PIN UDIMM) ===");
                sb.AppendLine("BƯỚC 1 — ĐO CHẬP NGUỒN VOM (Thang Ω / Diode, que đen chấm lỗ mát / tụ âm):");
                sb.AppendLine("  • Pin 236 (VDDSPD) : Điện áp chuẩn 3.3V — Trở kháng > 500 Ω (Nếu < 5 Ω -> chập tụ cạnh IC SPD 8 chân).");
                sb.AppendLine("  • Pin 51/54/170    : VDD / VDDQ (1.50V DDR3 / 1.35V DDR3L) — Trở kháng chuẩn > 20 Ω (Thấp < 2 Ω -> gẩy kiểm tụ MLCC hàng dọc).");
                sb.AppendLine("  • Pin 1 / Pin 67   : VREFDQ / VREFCA (0.75V) — Phải ~ 1/2 VDD, không chập GND.");
                sb.AppendLine("  • Pin 118 (SCL) / Pin 238 (SDA): Đường bus SPD I2C — đo diode với GND phải CÂN NHAU (~0.45V–0.65V). Lệch -> đứt trở 33Ω hoặc chết EEPROM.");
                sb.AppendLine();
                sb.AppendLine("BƯỚC 2 — NẠP LẠI EEPROM 24C02 (IC 8 CHÂN CẠNH RÌA THANH RAM):");
                sb.AppendLine("  • Chân 1,2,3 (A0,A1,A2) | Chân 4 (GND) | Chân 5 (SDA) | Chân 6 (SCL) | Chân 7 (WP=GND) | Chân 8 (VCC=3.3V).");
                sb.AppendLine("  • Dùng CH341A kẹp SOP8 trực tiếp được ở 3.3V (chọn 24C02 · 256 byte · 0x50).");
            }
            else if (g == "DDR5")
            {
                sb.AppendLine("=== SƠ ĐỒ ĐO VOM CỨU RAM DDR5 KHÔNG LÊN HÌNH (NO-POST · 288-PIN UDIMM) ===");
                sb.AppendLine("⚠ CẢNH BÁO SÁT THƯƠNG: KHÔNG kẹp thẳng 3.3V của CH341A vào chip SPD5118 / PMIC DDR5!");
                sb.AppendLine("   DDR5 nhận nguồn chính 5V (VIN_BULK) rồi hạ qua IC PMIC giữa thanh ra 1.1V (VDD/VDDQ), 1.8V (VPP), 1.0V (VIO).");
                sb.AppendLine();
                sb.AppendLine("BƯỚC 1 — ĐO CHẬP & ĐIỆN ÁP PMIC (Thang Ω, tháo thanh RAM ra bàn):");
                sb.AppendLine("  • Pin 4 / Pin 5 (VIN_BULK 5V) : Nếu chập 0–5 Ω với GND -> chết tụ đầu vào hoặc chết IC PMIC giữa thanh.");
                sb.AppendLine("  • Cuộn dây PMIC L1/L2 (VDD/VDDQ 1.1V): Trở kháng < 1–3 Ω thường là chết chập 1 viên chip DRAM.");
                sb.AppendLine("  • Cuộn dây L3 (VPP 1.8V) & tụ cạnh SPD5118 (VDD_MGMT 1.0V–1.8V): Kiểm tra xem tụ lọc gốm có chạm GND không.");
                sb.AppendLine("  • Pin 145 (HSCL) / Pin 146 (HSDA): Đường I2C/I3C tới SPD5118 — kiểm trở kháng đối xứng (~0.5V Diode).");
                sb.AppendLine();
                sb.AppendLine("BƯỚC 2 — CÁCH ĐỌC / CỨU SPD5118 (1024 BYTE · 0x50):");
                sb.AppendLine("  1) Khuyên dùng: Cắm mạch Arduino SPD-Reader-Writer qua đế DDR5 có LDO 1.8V/3.3V chuẩn hoặc RT809H.");
                sb.AppendLine("  2) Mẹo 0 đồng: Cắm 1 thanh sống ở A2 + thanh lỗi ở B2, chọn Target = 'SMBus #0' để đọc/kiểm CRC chip SPD5118.");
                sb.AppendLine("  3) Nếu bị lỗi đèn vàng/không POST sau chỉnh RGB/EPP: kiểm CRC Base (0-509) & xóa RSWP bằng SPD-Reader-Writer.");
            }
            else
            {
                sb.AppendLine("=== SƠ ĐỒ ĐO VOM CỨU RAM DDR4 KHÔNG LÊN HÌNH (NO-POST · 288-PIN UDIMM) ===");
                sb.AppendLine("BƯỚC 1 — ĐO NGUỒN CHỜ & CHẬP TỤ (Thang Ω / Diode — 90% ca sửa nhanh nằm ở đây!):");
                sb.AppendLine("  • Pin 284 (VDDSPD) : Nguồn riêng cho chip SPD EE1004 (2.5V–3.3V) — Chập GND (<10Ω) = thay tụ cạnh IC SPD 8 chân.");
                sb.AppendLine("  • Pin 287 / Pin 288 (VPP 2.5V): Chập GND = thường hỏng tụ VPP hoặc chip DRAM chạm nguồn kích wordline.");
                sb.AppendLine("  • Dãy Pin VDD (1.20V) : Chập < 1.5 Ω = thường đứt/chập tụ MLCC hàng trên hoặc chết 1 trong 8/16 chip nhớ.");
                sb.AppendLine("  • Pin 141 (SCL) / Pin 285 (SDA): Đo thang Diode phải bằng nhau (~0.45V–0.60V). Lệch hẳn = đứt đường mạch/trở gần chân vàng.");
                sb.AppendLine("  • Hàng trở bẹ RN (15Ω–39Ω): Soi kính lúp dọc trên chân vàng xem có con trở nào sứt/vỡ không (gây treo POST mã 55).");
                sb.AppendLine();
                sb.AppendLine("BƯỚC 2 — ĐỌC & NẠP LẠI EEPROM EE1004 (512 BYTE = 2 PAGE · 0x50):");
                sb.AppendLine("  • Chọn 'CH341A USB #0' (hoặc Arduino SPD-RW) — app TỰ ĐỘNG chuyển trang SPA0 (0x36) và SPA1 (0x37) đọc đủ 512 byte!");
                sb.AppendLine("  • Nếu thanh RAM bị RGB làm hỏng CRC hoặc trắng FF: mở/sinh Donor FW chuẩn -> bấm 'Nạp FW'.");
                sb.AppendLine("  • Nếu chip khóa ghi RSWP (thường gặp trên RAM có XMP/RGB): cần 'Xóa RSWP' qua mạch SPD-Reader-Writer có xung VHV 9V.");
            }
            return sb.ToString();
        }
    }
}
