using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;

namespace RamTestPro
{
    public class SpdCrcBlockResult
    {
        public string BlockName { get; set; }
        public int RangeStart { get; set; }
        public int RangeLength { get; set; }
        public int CrcOffset { get; set; }
        public ushort StoredCrc { get; set; }
        public ushort ComputedCrc { get; set; }
        public bool IsValid { get { return StoredCrc == ComputedCrc; } }
    }

    public class SpdDiffEntry
    {
        public int Offset { get; set; }
        public byte ExpectedByte { get; set; }
        public byte ActualByte { get; set; }
        public string Section { get; set; }
    }

    public class SpdDecodeResult
    {
        public bool ValidFile { get; set; }
        public string FilePath { get; set; }
        public string FileName { get; set; }
        public int FileSize { get; set; }
        public byte[] RawBytes { get; set; }
        public string DramGeneration { get; set; }
        public string ModuleType { get; set; }
        public string ModuleManufacturer { get; set; }
        public string DieManufacturer { get; set; }
        public string PartNumber { get; set; }
        public string SerialNumber { get; set; }
        public string ManufacturingDate { get; set; }
        public string VoltageText { get; set; }
        public int DensityGb { get; set; }
        public int DeviceWidthBits { get; set; }
        public int Ranks { get; set; }
        public int ChannelsPerDimm { get; set; }
        public int PrimaryBusWidthBits { get; set; }
        public bool HasEcc { get; set; }
        public int CapacityMB { get; set; }
        public int PhysicalChipCount { get; set; }
        public RamLayoutMode SuggestedPcbLayout { get; set; }
        public string GeometrySummary { get; set; }

        public int SpeedMTs { get; set; }
        public double TckNs { get; set; }
        public double TaaNs { get; set; }
        public double TrcdNs { get; set; }
        public double TrpNs { get; set; }
        public double TrasNs { get; set; }
        public double TrcNs { get; set; }
        public double TrfcNs { get; set; }
        public string TimingSummary { get; set; }
        public string ProfileSummary { get; set; }

        public List<SpdCrcBlockResult> CrcBlocks { get; set; }
        public List<string> LinterWarnings { get; set; }
        public string ErrorMessage { get; set; }

        public bool AllCrcValid
        {
            get
            {
                if (CrcBlocks == null || CrcBlocks.Count == 0) return false;
                for (int i = 0; i < CrcBlocks.Count; i++)
                    if (!CrcBlocks[i].IsValid) return false;
                return true;
            }
        }

        public string CrcSummaryText
        {
            get
            {
                if (CrcBlocks == null || CrcBlocks.Count == 0) return "Không có khối CRC";
                var parts = new List<string>();
                for (int i = 0; i < CrcBlocks.Count; i++)
                {
                    var b = CrcBlocks[i];
                    parts.Add(string.Format("{0}: {1} (0x{2:X4}{3})",
                        b.BlockName,
                        b.IsValid ? "OK" : "SAI",
                        b.StoredCrc,
                        b.IsValid ? "" : string.Format(" -> đúng 0x{0:X4}", b.ComputedCrc)));
                }
                return string.Join(" | ", parts);
            }
        }

        public SpdDecodeResult()
        {
            CrcBlocks = new List<SpdCrcBlockResult>();
            LinterWarnings = new List<string>();
            DramGeneration = "Unknown";
            ModuleType = "Unknown";
            ModuleManufacturer = "Unknown";
            DieManufacturer = "Unknown";
            PartNumber = "--";
            SerialNumber = "--";
            ManufacturingDate = "--";
            VoltageText = "--";
            GeometrySummary = "--";
            TimingSummary = "--";
            ProfileSummary = "JEDEC chuẩn";
            SuggestedPcbLayout = RamLayoutMode.X8SingleRank;
        }
    }

    public static class SpdAnalyzer
    {
        public static ushort ComputeCrc16(byte[] data, int offset, int length)
        {
            int crc = 0;
            int end = Math.Min(data.Length, offset + length);
            for (int i = offset; i < end; i++)
            {
                crc ^= (data[i] << 8);
                for (int b = 0; b < 8; b++)
                {
                    if ((crc & 0x8000) != 0)
                        crc = (crc << 1) ^ 0x1021;
                    else
                        crc <<= 1;
                }
            }
            return (ushort)(crc & 0xFFFF);
        }

        public static string LookupJedecManufacturer(byte contByte, byte idByte)
        {
            int bank = (contByte & 0x7F) + 1;
            int id = idByte & 0x7F;
            if (id == 0 || id == 0x7F) return "Unknown / Trống";

            // Bank 1 (cont = 0)
            if (bank == 1)
            {
                switch (id)
                {
                    case 0x01: return "AMD";
                    case 0x10: return "NEC";
                    case 0x1C: return "Mitsubishi";
                    case 0x2C: return "Micron Technology";
                    case 0x2D: return "SK Hynix (Hyundai)";
                    case 0x40: return "Mosel Vitelic";
                    case 0x43: return "Xerox";
                    case 0x4E: return "Samsung";
                    case 0x54: return "Fujitsu";
                    case 0x7A: return "Qimonda / Infineon";
                }
            }
            // Bank 2 (cont = 1)
            if (bank == 2)
            {
                switch (id)
                {
                    case 0x18: return "Kingston";
                    case 0x4F: return "Transcend";
                    case 0x51: return "Qimonda";
                    case 0x7A: return "Smart Modular";
                }
            }
            // Bank 3 (cont = 2)
            if (bank == 3)
            {
                switch (id)
                {
                    case 0x1E: return "Corsair";
                    case 0x25: return "Kingmax";
                    case 0x46: return "Elpida";
                    case 0x7F: return "Unknown";
                }
            }
            // Bank 4 (cont = 3)
            if (bank == 4)
            {
                switch (id)
                {
                    case 0x0B: return "Nanya Technology";
                    case 0x13: return "GeIL";
                    case 0x33: return "SpecTek (Micron)";
                    case 0x43: return "Ramaxel";
                }
            }
            // Bank 5 (cont = 4)
            if (bank == 5)
            {
                switch (id)
                {
                    case 0x1D: return "Winbond";
                    case 0x4B: return "ADATA";
                    case 0x4D: return "G.Skill";
                    case 0x6F: return "Team Group";
                }
            }
            // Bank 6 (cont = 5)
            if (bank == 6)
            {
                switch (id)
                {
                    case 0x02: return "Patriot Memory";
                    case 0x1B: return "Crucial Technology";
                    case 0x71: return "ATP Electronics";
                }
            }
            // Bank 7 (cont = 6)
            if (bank == 7)
            {
                switch (id)
                {
                    case 0x32: return "PNY Technologies";
                    case 0x57: return "AFOX / OEM";
                }
            }
            // Bank 8 (cont = 7)
            if (bank == 8)
            {
                switch (id)
                {
                    case 0x7A: return "Apacer";
                }
            }
            // Bank 9 (cont = 8)
            if (bank == 9)
            {
                switch (id)
                {
                    case 0x2B: return "Lexar";
                    case 0x6D: return "Klevv (Essencore)";
                }
            }
            // Bank 10 (cont = 9)
            if (bank == 10)
            {
                switch (id)
                {
                    case 0x1B: return "CXMT (ChangXin Memory)";
                    case 0x45: return "Netac";
                }
            }
            // Bank 11+ (cont >= 10)
            if (bank == 11 && id == 0x26) return "KingBank";
            if (bank == 12 && id == 0x68) return "V-Color";

            return string.Format("JEDEC Bank {0} ID 0x{1:X2}", bank, idByte);
        }

        public static SpdDecodeResult DecodeFile(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
                return new SpdDecodeResult { ValidFile = false, ErrorMessage = "Không tìm thấy file SPD." };
            byte[] raw = File.ReadAllBytes(path);
            var res = DecodeBytes(raw, Path.GetFileName(path));
            res.FilePath = path;
            return res;
        }

        public static SpdDecodeResult DecodeBytes(byte[] raw, string fileName)
        {
            var res = new SpdDecodeResult
            {
                FileName = fileName ?? "dump.bin",
                FileSize = raw != null ? raw.Length : 0,
                RawBytes = raw
            };

            if (raw == null || raw.Length < 128)
            {
                res.ValidFile = false;
                res.ErrorMessage = "File quá nhỏ (< 128 byte), không phải bản dump SPD hợp lệ (DDR3=256B, DDR4=512B, DDR5=1024B).";
                return res;
            }

            // Handle Thaiphoon Burner .thp header or raw binary seamlessly:
            // Standard JEDEC Byte 2 is DRAM device type (0x0B..0x15).
            byte devType = raw[2];
            res.ValidFile = true;

            switch (devType)
            {
                case 0x0B:
                    DecodeDdr3(raw, res);
                    break;
                case 0x0C:
                case 0x0E:
                    DecodeDdr4(raw, res);
                    break;
                case 0x12:
                    DecodeDdr5(raw, res);
                    break;
                case 0x0F:
                case 0x10:
                case 0x11:
                case 0x13:
                case 0x15:
                    DecodeLpddrGeneric(raw, devType, res);
                    break;
                default:
                    res.DramGeneration = string.Format("Không xác định (Byte2=0x{0:X2})", devType);
                    res.LinterWarnings.Add(string.Format("Byte 2 = 0x{0:X2} không khớp chuẩn JEDEC DDR3/DDR4/DDR5 — nghi dữ liệu EEPROM SPD bị corrupt hoặc không phải file SPD!", devType));
                    if (raw.Length >= 128)
                        AddCrcCheck(res, "Block 0 (0-125)", raw, 0, 126, 126);
                    break;
            }

            RunCommonSemanticChecks(res);
            return res;
        }

        private static void AddCrcCheck(SpdDecodeResult res, string name, byte[] raw, int start, int len, int crcOff)
        {
            if (crcOff + 1 >= raw.Length || start + len > raw.Length) return;
            ushort stored = (ushort)(raw[crcOff] | (raw[crcOff + 1] << 8));
            ushort calc = ComputeCrc16(raw, start, len);
            res.CrcBlocks.Add(new SpdCrcBlockResult
            {
                BlockName = name,
                RangeStart = start,
                RangeLength = len,
                CrcOffset = crcOff,
                StoredCrc = stored,
                ComputedCrc = calc
            });
        }

        private static string DecodeModuleType(byte b3, bool isDdr5)
        {
            int t = b3 & 0x0F;
            if (isDdr5)
            {
                switch (t)
                {
                    case 1: return "RDIMM";
                    case 2: return "UDIMM";
                    case 3: return "SO-DIMM";
                    case 4: return "LRDIMM";
                    case 5: return "CUDIMM";
                    case 6: return "CSODIMM";
                    case 10: return "DDIMM";
                    case 11: return "Soldered / CAMM2";
                    default: return "DDR5 Module (0x" + t.ToString("X") + ")";
                }
            }
            switch (t)
            {
                case 1: return "RDIMM";
                case 2: return "UDIMM";
                case 3: return "SO-DIMM";
                case 4: return "LRDIMM / Micro-DIMM";
                case 8: return "SO-RDIMM";
                case 11: return "LRDIMM";
                default: return "Module (0x" + t.ToString("X") + ")";
            }
        }

        private static string ReadAsciiTrim(byte[] raw, int offset, int len)
        {
            if (offset + len > raw.Length) return "--";
            var sb = new StringBuilder();
            for (int i = 0; i < len; i++)
            {
                byte c = raw[offset + i];
                if (c >= 0x20 && c <= 0x7E) sb.Append((char)c);
            }
            string s = sb.ToString().Trim();
            return string.IsNullOrEmpty(s) ? "--" : s;
        }

        private static string DecodeBcdDate(byte yByte, byte wByte)
        {
            if ((yByte == 0 && wByte == 0) || (yByte == 0xFF && wByte == 0xFF)) return "--";
            int y = ((yByte >> 4) * 10) + (yByte & 0x0F);
            int w = ((wByte >> 4) * 10) + (wByte & 0x0F);
            if (w < 1 || w > 53) return string.Format("20{0:00} (tuần 0x{1:X2})", y, wByte);
            return string.Format("Tuần {0:00} / 20{1:00}", w, y);
        }

        private static string ReadHexSerial(byte[] raw, int offset)
        {
            if (offset + 4 > raw.Length) return "--";
            return string.Format("{0:X2}{1:X2}{2:X2}{3:X2}", raw[offset], raw[offset + 1], raw[offset + 2], raw[offset + 3]);
        }

        private static int CyclesFromNs(double ns, double tckNs)
        {
            if (tckNs <= 0.05 || ns <= 0) return 0;
            // JEDEC inverse rounding rule (-0.001 ns tolerance)
            return (int)Math.Ceiling((ns / tckNs) - 0.01);
        }

        private static void DecodeDdr3(byte[] raw, SpdDecodeResult res)
        {
            res.DramGeneration = "DDR3";
            res.ModuleType = DecodeModuleType(raw[3], false);
            int crcLen = (raw[0] & 0x80) != 0 ? 117 : 126;
            AddCrcCheck(res, string.Format("Block 0 (0-{0})", crcLen - 1), raw, 0, crcLen, 126);

            int[] densTable = { 0, 0, 1, 2, 4, 8, 16 }; // Gb
            int dCode = raw[4] & 0x0F;
            int densGb = (dCode >= 0 && dCode < densTable.Length) ? densTable[dCode] : 0;
            int devWidth = 4 << (raw[7] & 0x07);
            int ranks = ((raw[7] >> 3) & 0x07) + 1;
            int busWidth = 8 << (raw[8] & 0x07);
            bool ecc = ((raw[8] >> 3) & 0x03) == 1;

            res.DensityGb = densGb;
            res.DeviceWidthBits = devWidth;
            res.Ranks = ranks;
            res.ChannelsPerDimm = 1;
            res.PrimaryBusWidthBits = busWidth;
            res.HasEcc = ecc;
            if (densGb > 0 && devWidth > 0)
            {
                res.CapacityMB = (densGb * 1024 / 8) * (busWidth / devWidth) * ranks;
                res.PhysicalChipCount = (busWidth / devWidth) * ranks + (ecc ? (8 / Math.Max(4, devWidth)) * ranks : 0);
            }

            bool v15 = (raw[6] & 0x01) == 0;
            bool v135 = (raw[6] & 0x02) != 0;
            res.VoltageText = v135 ? (v15 ? "1.35V / 1.5V (DDR3L)" : "1.35V (DDR3L)") : "1.50V";

            double mtb = (raw[11] > 0) ? ((double)raw[10] / raw[11]) : 0.125;
            double tck = raw[12] * mtb;
            double taa = raw[16] * mtb;
            double trcd = raw[18] * mtb;
            double trp = raw[20] * mtb;
            double tras = ((((raw[21] & 0x0F) << 8) | raw[22]) * mtb);
            double trc = ((((raw[21] & 0xF0) << 4) | raw[23]) * mtb);
            double trfc = (((raw[25] << 8) | raw[24]) * mtb);

            AssignTimings(res, tck, taa, trcd, trp, tras, trc, trfc);

            if (raw.Length >= 150)
            {
                res.ModuleManufacturer = LookupJedecManufacturer(raw[117], raw[118]);
                res.ManufacturingDate = DecodeBcdDate(raw[120], raw[121]);
                res.SerialNumber = ReadHexSerial(raw, 122);
                res.PartNumber = ReadAsciiTrim(raw, 128, 18);
                res.DieManufacturer = LookupJedecManufacturer(raw[148], raw[149]);
            }
            if (raw.Length >= 178 && raw[176] == 0x0C && raw[177] == 0x4A)
                res.ProfileSummary = "JEDEC + Intel XMP 1.x";

            FinalizeGeometry(res);
        }

        private static void DecodeDdr4(byte[] raw, SpdDecodeResult res)
        {
            res.DramGeneration = "DDR4";
            res.ModuleType = DecodeModuleType(raw[3], false);
            AddCrcCheck(res, "Block 0 (0-125)", raw, 0, 126, 126);
            if (raw.Length >= 256)
                AddCrcCheck(res, "Block 1 (128-253)", raw, 128, 126, 254);

            int[] densTable = { 0, 0, 1, 2, 4, 8, 16, 32 };
            int dCode = raw[4] & 0x0F;
            int densGb = (dCode >= 0 && dCode < densTable.Length) ? densTable[dCode] : 0;
            int devWidth = 4 << (raw[12] & 0x07);
            int ranks = ((raw[12] >> 3) & 0x07) + 1;
            int busWidth = 8 << (raw[13] & 0x07);
            bool ecc = ((raw[13] >> 3) & 0x03) == 1;

            res.DensityGb = densGb;
            res.DeviceWidthBits = devWidth;
            res.Ranks = ranks;
            res.ChannelsPerDimm = 1;
            res.PrimaryBusWidthBits = busWidth;
            res.HasEcc = ecc;
            res.VoltageText = "1.20V";

            if (densGb > 0 && devWidth > 0)
            {
                res.CapacityMB = (densGb * 1024 / 8) * (busWidth / devWidth) * ranks;
                res.PhysicalChipCount = (busWidth / devWidth) * ranks + (ecc ? (8 / Math.Max(4, devWidth)) * ranks : 0);
            }

            double tck = raw[18] * 0.125 + ((sbyte)raw[125]) * 0.001;
            double taa = raw[24] * 0.125 + ((sbyte)raw[123]) * 0.001;
            double trcd = raw[25] * 0.125 + ((sbyte)raw[122]) * 0.001;
            double trp = raw[26] * 0.125 + ((sbyte)raw[121]) * 0.001;
            double tras = ((((raw[27] & 0x0F) << 8) | raw[28]) * 0.125);
            double trc = ((((raw[27] & 0xF0) << 4) | raw[29]) * 0.125) + ((sbyte)raw[120]) * 0.001;
            double trfc = (((raw[31] << 8) | raw[30]) * 0.125);

            AssignTimings(res, tck, taa, trcd, trp, tras, trc, trfc);

            if (raw.Length >= 353)
            {
                res.ModuleManufacturer = LookupJedecManufacturer(raw[320], raw[321]);
                res.ManufacturingDate = DecodeBcdDate(raw[323], raw[324]);
                res.SerialNumber = ReadHexSerial(raw, 325);
                res.PartNumber = ReadAsciiTrim(raw, 329, 20);
                res.DieManufacturer = LookupJedecManufacturer(raw[350], raw[351]);
            }

            if (raw.Length >= 386 && raw[384] == 0x0C && raw[385] == 0x4A)
            {
                int xmpVerMaj = (raw[387] >> 4) & 0x0F;
                int xmpVerMin = raw[387] & 0x0F;
                res.ProfileSummary = string.Format("JEDEC + Intel XMP {0}.{1}", xmpVerMaj, xmpVerMin);
            }

            FinalizeGeometry(res);
        }

        private static void DecodeDdr5(byte[] raw, SpdDecodeResult res)
        {
            res.DramGeneration = "DDR5";
            res.ModuleType = DecodeModuleType(raw[3], true);
            if (raw.Length >= 512)
                AddCrcCheck(res, "Base Block (0-509)", raw, 0, 510, 510);

            int[] densTable = { 0, 4, 8, 12, 16, 24, 32, 48, 64 };
            int dCode = raw[4] & 0x1F;
            int densGb = (dCode >= 0 && dCode < densTable.Length) ? densTable[dCode] : 0;
            int devWidth = 4 << ((raw[6] >> 5) & 0x07);
            int ranks = raw.Length > 234 ? (((raw[234] >> 3) & 0x07) + 1) : 1;
            int busPerCh = raw.Length > 235 ? (8 << (raw[235] & 0x07)) : 32;
            int extPerCh = raw.Length > 235 ? (((raw[235] >> 3) & 0x03) * 4) : 0;
            int chPerDimm = raw.Length > 235 ? (1 << ((raw[235] >> 5) & 0x03)) : 2;
            bool ecc = extPerCh > 0;

            res.DensityGb = densGb;
            res.DeviceWidthBits = devWidth;
            res.Ranks = ranks;
            res.ChannelsPerDimm = chPerDimm;
            res.PrimaryBusWidthBits = busPerCh * chPerDimm;
            res.HasEcc = ecc;
            res.VoltageText = "1.10V (PMIC)";

            if (densGb > 0 && devWidth > 0 && busPerCh > 0)
            {
                res.CapacityMB = (densGb * 1024 / 8) * (busPerCh / devWidth) * ranks * chPerDimm;
                res.PhysicalChipCount = ((busPerCh + extPerCh) / devWidth) * ranks * chPerDimm;
            }

            double tck = ((raw[20] | (raw[21] << 8))) / 1000.0;
            double taa = ((raw[30] | (raw[31] << 8))) / 1000.0;
            double trcd = ((raw[32] | (raw[33] << 8))) / 1000.0;
            double trp = ((raw[34] | (raw[35] << 8))) / 1000.0;
            double tras = ((raw[36] | (raw[37] << 8))) / 1000.0;
            double trc = ((raw[38] | (raw[39] << 8))) / 1000.0;
            double trfc = (raw[42] | (raw[43] << 8)); // already ns in DDR5

            AssignTimings(res, tck, taa, trcd, trp, tras, trc, trfc);

            if (raw.Length >= 555)
            {
                res.ModuleManufacturer = LookupJedecManufacturer(raw[512], raw[513]);
                res.ManufacturingDate = DecodeBcdDate(raw[515], raw[516]);
                res.SerialNumber = ReadHexSerial(raw, 517);
                res.PartNumber = ReadAsciiTrim(raw, 521, 30);
                res.DieManufacturer = LookupJedecManufacturer(raw[552], raw[553]);
            }

            var profs = new List<string>();
            profs.Add("JEDEC");
            if (raw.Length >= 704 && raw[640] == 0x0C && raw[641] == 0x4A)
            {
                profs.Add("Intel XMP 3.0");
                AddCrcCheck(res, "XMP 3.0 Header (640-701)", raw, 640, 62, 702);
                if (raw.Length >= 768 && (raw[644] & 0x01) != 0)
                    AddCrcCheck(res, "XMP 3.0 Profile 1", raw, 704, 62, 766);
            }
            bool hasExpo = (raw.Length >= 836 && raw[832] == 0x45 && raw[833] == 0x58 && raw[834] == 0x50 && raw[835] == 0x4F)
                        || (raw.Length >= 644 && raw[640] == 0x45 && raw[641] == 0x58 && raw[642] == 0x50 && raw[643] == 0x4F);
            if (hasExpo) profs.Add("AMD EXPO");
            res.ProfileSummary = string.Join(" + ", profs);

            FinalizeGeometry(res);
        }

        private static void DecodeLpddrGeneric(byte[] raw, byte devType, SpdDecodeResult res)
        {
            res.DramGeneration = devType == 0x0F ? "LPDDR3" : (devType == 0x10 ? "LPDDR4" : (devType == 0x11 ? "LPDDR4X" : (devType == 0x13 ? "LPDDR5" : "LPDDR5X")));
            res.ModuleType = "Soldered Onboard / CAMM";
            res.VoltageText = devType >= 0x13 ? "1.05V" : "1.10V";
            AddCrcCheck(res, "Block 0 (0-125)", raw, 0, 126, 126);
            res.SuggestedPcbLayout = RamLayoutMode.X16FourChip;
            res.GeometrySummary = res.DramGeneration + " Onboard (khuyến nghị sơ đồ 4 chip x16)";
        }

        private static void AssignTimings(SpdDecodeResult res, double tck, double taa, double trcd, double trp, double tras, double trc, double trfc)
        {
            res.TckNs = tck;
            res.TaaNs = taa;
            res.TrcdNs = trcd;
            res.TrpNs = trp;
            res.TrasNs = tras;
            res.TrcNs = trc;
            res.TrfcNs = trfc;

            if (tck > 0.1 && tck < 5.0)
            {
                res.SpeedMTs = (int)Math.Round(2000.0 / tck);
                int cl = CyclesFromNs(taa, tck);
                int rcd = CyclesFromNs(trcd, tck);
                int rp = CyclesFromNs(trp, tck);
                int ras = CyclesFromNs(tras, tck);
                int rc = CyclesFromNs(trc, tck);
                res.TimingSummary = string.Format("{0} MT/s · CL{1}-{2}-{3}-{4} (tRC={5}, tRFC={6:0}ns)",
                    res.SpeedMTs, cl, rcd, rp, ras, rc, trfc);
            }
            else
            {
                res.TimingSummary = "Timing bất thường (tCK ngoài ngưỡng)";
            }
        }

        private static void FinalizeGeometry(SpdDecodeResult res)
        {
            if (res.DramGeneration == "DDR5")
                res.SuggestedPcbLayout = RamLayoutMode.Ddr5DualSub;
            else if (res.DeviceWidthBits == 16)
                res.SuggestedPcbLayout = RamLayoutMode.X16FourChip;
            else if (res.Ranks >= 2)
                res.SuggestedPcbLayout = RamLayoutMode.X8DualRank;
            else
                res.SuggestedPcbLayout = RamLayoutMode.X8SingleRank;

            double gb = res.CapacityMB / 1024.0;
            res.GeometrySummary = string.Format("{0:0.##} GB ({1}Rx{2} · {3} chip {4}Gb · Bus {5}-bit{6})",
                gb, res.Ranks, res.DeviceWidthBits, res.PhysicalChipCount, res.DensityGb,
                res.PrimaryBusWidthBits, res.HasEcc ? " + ECC" : "");
        }

        private static void RunCommonSemanticChecks(SpdDecodeResult res)
        {
            if (!res.AllCrcValid)
                res.LinterWarnings.Add("Phát hiện SAI CRC-16 JEDEC — dữ liệu EEPROM SPD bị lỗi checksum! Mainboard có thể không nhận RAM hoặc treo POST. Có thể bấm 'Tự sửa CRC-16' nếu dữ liệu gốc đúng, hoặc chép từ file .bin thanh sống cùng mã.");

            if (res.TrasNs > 0 && res.TrpNs > 0 && res.TrcNs > 0 && res.TrcNs + 0.25 < (res.TrasNs + res.TrpNs))
                res.LinterWarnings.Add(string.Format("Lỗi logic Timing (Linter): tRC ({0:0.00}ns) < tRAS + tRP ({1:0.00}ns) — dễ gây mất ổn định hoặc không boot!", res.TrcNs, res.TrasNs + res.TrpNs));

            if (res.SpeedMTs > 0 && (res.SpeedMTs < 800 || res.SpeedMTs > 12800))
                res.LinterWarnings.Add(string.Format("Tốc độ JEDEC giải mã bất thường ({0} MT/s) — kiểm tra byte tCKmin.", res.SpeedMTs));

            if (res.CapacityMB <= 0 && res.DramGeneration.StartsWith("DDR"))
                res.LinterWarnings.Add("Không tính được dung lượng từ byte Geometry — nghi hỏng byte 4/12/13 (DDR4) hoặc 4/6/234/235 (DDR5).");

            if (res.PartNumber == "--" || res.ModuleManufacturer.StartsWith("Unknown"))
                res.LinterWarnings.Add("Thiếu thông tin Part Number hoặc Hãng sản xuất Module (JEP106) trong EEPROM SPD.");
        }

        public static byte[] BuildCrcRepairedBytes(SpdDecodeResult decoded, out int fixedBlocks)
        {
            fixedBlocks = 0;
            if (decoded == null || decoded.RawBytes == null) return null;
            byte[] copy = (byte[])decoded.RawBytes.Clone();
            for (int i = 0; i < decoded.CrcBlocks.Count; i++)
            {
                var blk = decoded.CrcBlocks[i];
                if (!blk.IsValid && blk.CrcOffset + 1 < copy.Length)
                {
                    ushort crc = ComputeCrc16(copy, blk.RangeStart, blk.RangeLength);
                    copy[blk.CrcOffset] = (byte)(crc & 0xFF);
                    copy[blk.CrcOffset + 1] = (byte)((crc >> 8) & 0xFF);
                    fixedBlocks++;
                }
            }
            return copy;
        }

        public static List<SpdDiffEntry> DiffSpdBytes(byte[] donor, byte[] target)
        {
            var list = new List<SpdDiffEntry>();
            if (donor == null || target == null) return list;
            bool isDdr5 = (donor.Length > 2 && donor[2] == 0x12) || (target.Length > 2 && target[2] == 0x12);
            int len = Math.Min(donor.Length, target.Length);
            for (int i = 0; i < len; i++)
            {
                if (donor[i] != target[i])
                {
                    list.Add(new SpdDiffEntry
                    {
                        Offset = i,
                        ExpectedByte = donor[i],
                        ActualByte = target[i],
                        Section = ClassifyOffset(i, isDdr5)
                    });
                }
            }
            return list;
        }

        private static string ClassifyOffset(int off, bool isDdr5)
        {
            if (isDdr5)
            {
                if (off <= 15) return "Header & Geometry";
                if (off <= 127) return "JEDEC Timings";
                if (off <= 255) return "Module Config / Bus";
                if (off == 510 || off == 511) return "Base CRC-16";
                if (off >= 512 && off <= 554) return "Mfg / Serial / Part / Die";
                if (off >= 640) return "XMP 3.0 / EXPO Profile";
                return "JEDEC Reserved";
            }
            if (off <= 15) return "Header & Geometry";
            if (off <= 125) return "JEDEC Timings";
            if (off == 126 || off == 127) return "Block 0 CRC-16";
            if (off == 254 || off == 255) return "Block 1 CRC-16";
            if (off >= 320 && off <= 352) return "Mfg / Serial / Part / Die";
            if (off >= 384) return "XMP 2.0 / User Area";
            return "Module Specific";
        }

        public static string FormatHexDump(byte[] raw, int maxBytes = 512)
        {
            if (raw == null || raw.Length == 0) return "";
            var sb = new StringBuilder();
            int len = Math.Min(raw.Length, maxBytes);
            sb.AppendLine("Offset  00 01 02 03 04 05 06 07  08 09 0A 0B 0C 0D 0E 0F  ASCII");
            sb.AppendLine("------  -----------------------------------------------  ----------------");
            for (int i = 0; i < len; i += 16)
            {
                sb.AppendFormat("0x{0:X3}   ", i);
                var ascii = new StringBuilder();
                for (int j = 0; j < 16; j++)
                {
                    if (j == 8) sb.Append(" ");
                    if (i + j < len)
                    {
                        byte b = raw[i + j];
                        sb.AppendFormat("{0:X2} ", b);
                        ascii.Append(b >= 0x20 && b <= 0x7E ? (char)b : '.');
                    }
                    else
                    {
                        sb.Append("   ");
                    }
                }
                sb.Append(" ").AppendLine(ascii.ToString());
            }
            if (raw.Length > len)
                sb.AppendFormat("... (Hiển thị {0}/{1} byte đầu tiên)", len, raw.Length);
            return sb.ToString();
        }

        // Generates a realistic DDR4-3200 16GB 2Rx8 SK Hynix SPD dump with optional corrupted CRC for demo/verification
        public static byte[] CreateSampleDdr4Spd(bool corruptCrc)
        {
            byte[] b = new byte[512];
            b[0] = 0x23; b[1] = 0x12; b[2] = 0x0C; // DDR4
            b[3] = 0x02; // UDIMM
            b[4] = 0x85; // 8Gb density
            b[11] = 0x03; // 1.2V
            b[12] = 0x09; // 2 Ranks, x8
            b[13] = 0x03; // 64-bit non-ECC
            b[18] = 0x05; // tCK = 0.625ns (3200 MT/s)
            b[24] = 0x6E; // tAA = 13.75ns (CL22)
            b[25] = 0x6E; // tRCD = 13.75ns
            b[26] = 0x6E; // tRP = 13.75ns
            b[27] = 0x11; // upper nibbles
            b[28] = 0x00; // tRAS = 32.0ns
            b[29] = 0x6E; // tRC = 45.75ns
            b[30] = 0xF0; b[31] = 0x0A; // tRFC1 = 350ns
            // Module Mfg = Kingston (Bank 2 ID 0x98 -> cont=1, id=0x98)
            b[320] = 0x01; b[321] = 0x98;
            b[323] = 0x25; b[324] = 0x18; // Week 18 / 2025
            b[325] = 0x4A; b[326] = 0x7C; b[327] = 0x91; b[328] = 0xE2;
            byte[] part = Encoding.ASCII.GetBytes("KF432C16BB1/16      ");
            Array.Copy(part, 0, b, 329, part.Length);
            // Die Mfg = SK Hynix (Bank 1 ID 0xAD -> cont=0, id=0xAD)
            b[350] = 0x80; b[351] = 0xAD;
            // XMP 2.0 signature
            b[384] = 0x0C; b[385] = 0x4A; b[387] = 0x20;

            ushort c0 = ComputeCrc16(b, 0, 126);
            b[126] = (byte)(c0 & 0xFF);
            b[127] = (byte)((c0 >> 8) & 0xFF);
            ushort c1 = ComputeCrc16(b, 128, 126);
            b[254] = (byte)(c1 & 0xFF);
            b[255] = (byte)((c1 >> 8) & 0xFF);

            if (corruptCrc)
                b[126] ^= 0xFF; // Simulate corrupted Block 0 CRC checksum
            return b;
        }

        public static string FindExternalTool(params string[] exeNames)
        {
            AutoProvisioner.EnsureEmbeddedExtracted();
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string[] dirs = { baseDir, AutoProvisioner.SpdRwDir, AutoProvisioner.ToolsDir, ThermalMonitor.SensorEngineDir, Path.Combine(baseDir, "tools") };
            for (int d = 0; d < dirs.Length; d++)
            {
                if (!Directory.Exists(dirs[d])) continue;
                for (int i = 0; i < exeNames.Length; i++)
                {
                    string candidate = Path.Combine(dirs[d], exeNames[i]);
                    if (File.Exists(candidate)) return candidate;
                }
            }
            return null;
        }

        public static bool LaunchExternalOrUrl(string fallbackUrl, params string[] exeNames)
        {
            try
            {
                string found = FindExternalTool(exeNames);
                if (!string.IsNullOrEmpty(found))
                {
                    Process.Start(new ProcessStartInfo(found) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(found) });
                    return true;
                }
                Process.Start(new ProcessStartInfo(fallbackUrl) { UseShellExecute = true });
                return false;
            }
            catch { return false; }
        }
    }
}
