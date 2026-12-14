using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;

namespace RamTestPro
{
    public class SystemMachineInfo
    {
        public string MachineName;
        public string CpuName;
        public int LogicalProcessors;
        public string OsVersion;
        public bool IsAdmin;
        public bool IsOnBattery;
        public int BatteryPercent;
        public bool IsWinPe;
    }

    public class MemoryStatusInfo
    {
        public ulong TotalPhysicalBytes;
        public ulong AvailablePhysicalBytes;
        public uint MemoryLoadPercent;
        public double TotalGB { get { return TotalPhysicalBytes / (1024.0 * 1024.0 * 1024.0); } }
        public double AvailableGB { get { return AvailablePhysicalBytes / (1024.0 * 1024.0 * 1024.0); } }
        public ulong AvailableMB { get { return AvailablePhysicalBytes / (1024UL * 1024UL); } }
    }

    public class RamStickInfo
    {
        public string DeviceLocator;
        public string BankLocator;
        public string Manufacturer;
        public string PartNumber;
        public string SerialNumber;
        public string FormFactor;
        public string MemoryType;
        public ulong CapacityMB;
        public int SpeedMHz;
        public int RatedSpeedMHz;
        public int ConfiguredSpeedMHz;
        public int ConfiguredVoltageMv;
        public int RankCount;
        public bool IsSolderedOnboard;
        public int TotalWidth;
        public int DataWidth;
        public bool HasEcc { get { return TotalWidth > DataWidth && DataWidth > 0; } }

        public string Summary
        {
            get
            {
                string cap = CapacityMB >= 1024 ? string.Format("{0:0.#} GB", CapacityMB / 1024.0) : string.Format("{0} MB", CapacityMB);
                string spd = SpeedMHz > 0 ? string.Format("{0} MHz", SpeedMHz) : "N/A";
                string ecc = HasEcc ? " [ECC]" : "";
                string mfg = string.IsNullOrWhiteSpace(Manufacturer) ? "Unknown" : Manufacturer.Trim();
                string part = string.IsNullOrWhiteSpace(PartNumber) ? "" : " (" + PartNumber.Trim() + ")";
                return string.Format("{0}: {1} {2} {3} - {4}{5}{6}", DeviceLocator, cap, MemoryType, spd, mfg, part, ecc);
            }
        }
    }

    public class WheaErrorSummary
    {
        public int TotalEvents;
        public int CorrectedEvents;
        public int UncorrectedEvents;
        public List<string> RecentMessages = new List<string>();
        public string ReadError;
    }

    public static class HardwareInfo
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private class MEMORYSTATUSEX
        {
            public uint dwLength;
            public uint dwMemoryLoad;
            public ulong ullTotalPhys;
            public ulong ullAvailPhys;
            public ulong ullTotalPageFile;
            public ulong ullAvailPageFile;
            public ulong ullTotalVirtual;
            public ulong ullAvailVirtual;
            public ulong ullAvailExtendedVirtual;
            public MEMORYSTATUSEX()
            {
                dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX));
            }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GlobalMemoryStatusEx([In, Out] MEMORYSTATUSEX lpBuffer);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint GetSystemFirmwareTable(uint FirmwareTableProviderSignature, uint FirmwareTableID, IntPtr pFirmwareTableBuffer, uint BufferSize);

        [StructLayout(LayoutKind.Sequential)]
        private struct SYSTEM_POWER_STATUS
        {
            public byte ACLineStatus; // 0 = Offline (Battery), 1 = Online (AC), 255 = Unknown
            public byte BatteryFlag;
            public byte BatteryLifePercent;
            public byte SystemStatusFlag;
            public uint BatteryLifeTime;
            public uint BatteryFullLifeTime;
        }

        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS lpSystemPowerStatus);

        public static bool DetectWinPe()
        {
            try
            {
                using (var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\MiniNT"))
                    return k != null;
            }
            catch { return false; }
        }

        public static SystemMachineInfo GetMachineInfo()
        {
            string cpu = "Unknown CPU";
            try
            {
                using (var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0"))
                {
                    if (key != null)
                    {
                        var val = key.GetValue("ProcessorNameString") as string;
                        if (!string.IsNullOrWhiteSpace(val)) cpu = val.Trim();
                    }
                }
            }
            catch { }

            string os = Environment.OSVersion.VersionString;
            try
            {
                using (var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                {
                    if (key != null)
                    {
                        string prod = key.GetValue("ProductName") as string ?? "Windows";
                        string disp = key.GetValue("DisplayVersion") as string ?? "";
                        string build = key.GetValue("CurrentBuild") as string ?? "";
                        os = string.Format("{0} {1} (Build {2})", prod, disp, build).Trim();
                    }
                }
            }
            catch { }

            bool onBattery = false;
            int batPct = 100;
            try
            {
                SYSTEM_POWER_STATUS pwr;
                if (GetSystemPowerStatus(out pwr))
                {
                    onBattery = (pwr.ACLineStatus == 0);
                    batPct = pwr.BatteryLifePercent <= 100 ? pwr.BatteryLifePercent : 100;
                }
            }
            catch { }

            return new SystemMachineInfo
            {
                MachineName = Environment.MachineName,
                CpuName = cpu,
                LogicalProcessors = Environment.ProcessorCount,
                OsVersion = os,
                IsAdmin = IsAdministrator(),
                IsOnBattery = onBattery,
                BatteryPercent = batPct,
                IsWinPe = DetectWinPe()
            };
        }

        public static bool IsAdministrator()
        {
            try
            {
                using (WindowsIdentity id = WindowsIdentity.GetCurrent())
                {
                    WindowsPrincipal principal = new WindowsPrincipal(id);
                    return principal.IsInRole(WindowsBuiltInRole.Administrator);
                }
            }
            catch { return false; }
        }

        public static MemoryStatusInfo GetMemoryStatus()
        {
            MEMORYSTATUSEX st = new MEMORYSTATUSEX();
            if (GlobalMemoryStatusEx(st))
            {
                return new MemoryStatusInfo
                {
                    TotalPhysicalBytes = st.ullTotalPhys,
                    AvailablePhysicalBytes = st.ullAvailPhys,
                    MemoryLoadPercent = st.dwMemoryLoad
                };
            }
            return new MemoryStatusInfo();
        }

        public static List<RamStickInfo> GetSmbiosRamSticks()
        {
            var result = new List<RamStickInfo>();
            try
            {
                // 'RSMB' = 0x52534D42
                const uint RSMB = 0x52534D42;
                uint size = GetSystemFirmwareTable(RSMB, 0, IntPtr.Zero, 0);
                if (size == 0) return result;

                IntPtr buf = Marshal.AllocHGlobal((int)size);
                try
                {
                    uint written = GetSystemFirmwareTable(RSMB, 0, buf, size);
                    if (written == 0) return result;

                    byte[] data = new byte[written];
                    Marshal.Copy(buf, data, 0, (int)written);

                    // RawSMBIOSData header is 8 bytes
                    if (data.Length <= 8) return result;
                    int offset = 8;

                    while (offset + 4 <= data.Length)
                    {
                        byte type = data[offset];
                        byte length = data[offset + 1];
                        if (length < 4 || offset + length > data.Length) break;

                        int stringsStart = offset + length;
                        List<string> strings = new List<string>();
                        int pos = stringsStart;

                        while (pos < data.Length)
                        {
                            if (data[pos] == 0)
                            {
                                pos++;
                                if (pos < data.Length && data[pos] == 0)
                                {
                                    pos++;
                                    break;
                                }
                                if (strings.Count == 0 && pos < data.Length && data[pos - 1] == 0)
                                {
                                    // empty string section terminated by \0\0
                                }
                            }
                            else
                            {
                                int start = pos;
                                while (pos < data.Length && data[pos] != 0) pos++;
                                strings.Add(Encoding.ASCII.GetString(data, start, pos - start).Trim());
                                if (pos < data.Length && data[pos] == 0) pos++;
                                if (pos < data.Length && data[pos] == 0)
                                {
                                    pos++;
                                    break;
                                }
                            }
                        }

                        if (type == 17 && length >= 21)
                        {
                            ushort totalWidth = BitConverter.ToUInt16(data, offset + 8);
                            ushort dataWidth = BitConverter.ToUInt16(data, offset + 10);
                            ushort sizeField = BitConverter.ToUInt16(data, offset + 12);

                            ulong capMB = 0;
                            if (sizeField == 0x7FFF && length >= 32)
                            {
                                capMB = BitConverter.ToUInt32(data, offset + 28) & 0x7FFFFFFFU;
                            }
                            else if (sizeField != 0 && sizeField != 0xFFFF)
                            {
                                if ((sizeField & 0x8000) != 0)
                                    capMB = (ulong)(sizeField & 0x7FFF) / 1024UL; // KB -> MB
                                else
                                    capMB = (ulong)sizeField;
                            }

                            if (capMB > 0)
                            {
                                byte formFactorByte = length >= 15 ? data[offset + 14] : (byte)0;
                                string devLoc = GetSmbiosString(strings, data[offset + 16]);
                                string bankLoc = GetSmbiosString(strings, data[offset + 17]);
                                byte memTypeByte = data[offset + 18];
                                ushort ratedSpeed = length >= 23 ? BitConverter.ToUInt16(data, offset + 21) : (ushort)0;
                                string mfg = length >= 24 ? GetSmbiosString(strings, data[offset + 23]) : "";
                                string serial = length >= 25 ? CleanSerialNumber(GetSmbiosString(strings, data[offset + 24])) : "";
                                string part = length >= 27 ? GetSmbiosString(strings, data[offset + 26]) : "";
                                int ranks = (length >= 28) ? (data[offset + 27] & 0x0F) : 0;
                                ushort cfgSpeed = (length >= 34) ? BitConverter.ToUInt16(data, offset + 32) : (ushort)0;
                                ushort cfgVolt = (length >= 40) ? BitConverter.ToUInt16(data, offset + 38) : (ushort)0;
                                if (cfgSpeed == 0xFFFF) cfgSpeed = 0;
                                if (cfgVolt == 0xFFFF || cfgVolt > 5000) cfgVolt = 0;

                                string memTypeName = DecodeMemoryType(memTypeByte);
                                string formName = DecodeFormFactor(formFactorByte);
                                int effectiveSpeed = cfgSpeed > 0 ? cfgSpeed : ratedSpeed;
                                bool isOnboard = (formFactorByte == 0x0B)
                                    || memTypeName.IndexOf("LPDDR", StringComparison.OrdinalIgnoreCase) >= 0
                                    || (devLoc ?? "").IndexOf("ONBOARD", StringComparison.OrdinalIgnoreCase) >= 0;

                                result.Add(new RamStickInfo
                                {
                                    DeviceLocator = string.IsNullOrEmpty(devLoc) ? "DIMM" : devLoc,
                                    BankLocator = bankLoc,
                                    Manufacturer = mfg,
                                    PartNumber = part,
                                    SerialNumber = serial,
                                    FormFactor = formName,
                                    MemoryType = memTypeName,
                                    CapacityMB = capMB,
                                    SpeedMHz = effectiveSpeed,
                                    RatedSpeedMHz = ratedSpeed,
                                    ConfiguredSpeedMHz = cfgSpeed,
                                    ConfiguredVoltageMv = cfgVolt,
                                    RankCount = ranks,
                                    IsSolderedOnboard = isOnboard,
                                    TotalWidth = totalWidth == 0xFFFF ? 0 : totalWidth,
                                    DataWidth = dataWidth == 0xFFFF ? 0 : dataWidth
                                });
                            }
                        }

                        if (type == 127) break; // End-of-table
                        offset = pos;
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(buf);
                }
            }
            catch
            {
                // Ignore SMBIOS read errors gracefully
            }
            return result;
        }

        private static string GetSmbiosString(List<string> strings, byte index)
        {
            if (index == 0 || index > strings.Count) return "";
            return strings[index - 1];
        }

        private static string DecodeMemoryType(byte code)
        {
            switch (code)
            {
                case 0x12: return "DDR";
                case 0x13: return "DDR2";
                case 0x18: return "DDR3";
                case 0x1A: return "DDR4";
                case 0x1B: return "LPDDR";
                case 0x1C: return "LPDDR2";
                case 0x1D: return "LPDDR3";
                case 0x1E: return "LPDDR4";
                case 0x22: return "DDR5";
                case 0x23: return "LPDDR5";
                default: return "RAM";
            }
        }

        private static string DecodeFormFactor(byte code)
        {
            switch (code)
            {
                case 0x09: return "DIMM";
                case 0x0B: return "Row of Chips (Onboard)";
                case 0x0C: return "SODIMM";
                case 0x0D: return "SRIMM";
                default: return "DIMM";
            }
        }

        public static string CleanSerialNumber(string raw)
        {
            string s = (raw ?? "").Trim();
            if (s.Length < 3) return "";
            string up = s.ToUpperInvariant();
            if (up == "00000000" || up == "FFFFFFFF" || up == "UNKNOWN" || up == "NO DIMM"
                || up == "SERNUM" || up == "NONE" || up == "N/A" || up == "NOT SPECIFIED"
                || up.Contains("TO BE FILLED") || up == "123456789" || up == "000000000000")
                return "";
            return s;
        }

        public static string CheckWindowsMemoryDiagnosticHistory(int maxDays = 90)
        {
            if (DetectWinPe()) return "";
            try
            {
                DateTime cutoff = DateTime.Now.AddDays(-maxDays);
                using (EventLog log = new EventLog("System"))
                {
                    for (int i = log.Entries.Count - 1; i >= 0; i--)
                    {
                        EventLogEntry entry = log.Entries[i];
                        if (entry.TimeGenerated < cutoff) break;
                        if (entry.Source.IndexOf("MemoryDiagnostics-Results", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            long eid = entry.InstanceId & 0xFFFF;
                            string st = (eid == 1102 || eid == 1202 || (entry.Message ?? "").IndexOf("error", StringComparison.OrdinalIgnoreCase) >= 0)
                                ? "PHÁT HIỆN LỖI"
                                : "ĐẠT (0 lỗi)";
                            return string.Format("Windows Memory Diagnostic ({0:dd/MM/yyyy HH:mm}): {1} (Event ID {2})", entry.TimeGenerated, st, eid);
                        }
                    }
                }
            }
            catch { }
            return "";
        }

        public static List<string> CheckSmbiosSpdIntegrity(MemoryStatusInfo mem, List<RamStickInfo> sticks)
        {
            var warnings = new List<string>();
            if (sticks == null || sticks.Count == 0)
            {
                warnings.Add("Không đọc được bảng SMBIOS Type 17 (có thể do máy ảo, BIOS ẩn SMBIOS hoặc chip SPD không phản hồi).");
                return warnings;
            }

            ulong smbiosTotalMB = 0;
            int badSpeedCount = 0;
            int unknownPartCount = 0;

            foreach (var s in sticks)
            {
                smbiosTotalMB += s.CapacityMB;
                if (s.SpeedMHz <= 0) badSpeedCount++;
                if (string.IsNullOrWhiteSpace(s.PartNumber) || s.PartNumber.IndexOf("Unknown", StringComparison.OrdinalIgnoreCase) >= 0)
                    unknownPartCount++;
            }

            ulong osTotalMB = mem != null ? (mem.TotalPhysicalBytes / (1024UL * 1024UL)) : 0;
            if (smbiosTotalMB > 0 && osTotalMB > 0)
            {
                long diffMB = (long)smbiosTotalMB - (long)osTotalMB;
                // Allow up to ~2.5 GB reserved by iGPU/hardware; flag if huge mismatch (>20% missing)
                if (diffMB > 2560 && (double)osTotalMB < smbiosTotalMB * 0.80)
                {
                    warnings.Add(string.Format("Lệch dung lượng RAM bất thường: SMBIOS thấy {0} MB nhưng Windows chỉ nhận {1} MB (thiếu {2} MB) — nghi lỗi SPD/FW, cong chân socket CPU hoặc 1 thanh không ăn kênh!",
                        smbiosTotalMB, osTotalMB, diffMB));
                }
            }

            if (badSpeedCount > 0)
                warnings.Add(string.Format("Có {0} thanh/kênh báo tốc độ 0 MT/s — kiểm tra lại tiếp xúc khe RAM hoặc dữ liệu SPD.", badSpeedCount));
            if (unknownPartCount == sticks.Count && sticks.Count > 0)
                warnings.Add("Không đọc được mã linh kiện (Part Number) từ SPD — có thể RAM OEM không ghi đủ SPD hoặc lỗi nhẹ vùng SPD.");

            return warnings;
        }

        public static WheaErrorSummary CheckWheaErrorsSince(DateTime since)
        {
            var summary = new WheaErrorSummary();
            try
            {
                using (EventLog log = new EventLog("System"))
                {
                    int count = log.Entries.Count;
                    for (int i = count - 1; i >= 0; i--)
                    {
                        EventLogEntry entry = log.Entries[i];
                        if (entry.TimeGenerated < since) break;
                        if (string.Equals(entry.Source, "Microsoft-Windows-WHEA-Logger", StringComparison.OrdinalIgnoreCase) ||
                            entry.Source.IndexOf("WHEA", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            summary.TotalEvents++;
                            if (entry.EntryType == EventLogEntryType.Error)
                                summary.UncorrectedEvents++;
                            else
                                summary.CorrectedEvents++;

                            if (summary.RecentMessages.Count < 10)
                            {
                                string msg = entry.Message ?? "";
                                if (msg.Length > 180) msg = msg.Substring(0, 180) + "...";
                                summary.RecentMessages.Add(string.Format("[{0:HH:mm:ss}] ID={1}: {2}", entry.TimeGenerated, entry.InstanceId, msg.Replace("\r\n", " ")));
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                summary.ReadError = ex.Message;
            }
            return summary;
        }
    }
}
