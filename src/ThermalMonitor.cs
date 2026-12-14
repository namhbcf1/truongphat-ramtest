using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.IO.MemoryMappedFiles;
using System.Management;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace RamTestPro
{
    public class ThermalSample
    {
        public double Seconds;
        public double CpuTempC;   // NaN if unknown
        public double RamTempC;   // NaN if unknown
        public double VcoreV;     // NaN if unknown
        public double VdimmV;     // NaN if unknown
        public long CumulativeErrors;
    }

    public class ThermalAnalysis
    {
        public string Source = "Không có cảm biến";
        public int SampleCount;
        public double CpuMin = double.NaN, CpuMax = double.NaN;
        public double RamMin = double.NaN, RamMax = double.NaN;
        public double VcoreMin = double.NaN, VcoreMax = double.NaN;
        public double VdimmMin = double.NaN, VdimmMax = double.NaN;
        public double FirstErrorSec = -1;
        public double FirstErrorTemp = double.NaN;
        public string Classification = "Chưa có dữ liệu";
        public string ClassColor = "muted";
        public string Verdict = "Chưa chạy test.";
    }

    /// <summary>
    /// Samples CPU / RAM temperature and Vcore / VDIMM during a test run.
    /// Sources (best first): LibreHardwareMonitor WMI, OpenHardwareMonitor WMI, ACPI thermal zone (root\wmi), perf counter thermal zone.
    /// </summary>
    public class ThermalMonitor : IDisposable
    {
        private readonly List<ThermalSample> _samples = new List<ThermalSample>();
        private readonly object _lock = new object();
        private Timer _timer;
        private DateTime _start;
        private Func<long> _errorProvider;
        private string _source = "";

        public event Action<ThermalSample> OnSample;

        public string SourceName { get { return string.IsNullOrEmpty(_source) ? "Không có cảm biến" : _source; } }

        public List<ThermalSample> Snapshot()
        {
            lock (_lock) return new List<ThermalSample>(_samples);
        }

        public void Start(Func<long> errorProvider, int intervalMs = 2000)
        {
            Stop();
            lock (_lock) _samples.Clear();
            _errorProvider = errorProvider;
            _start = DateTime.Now;
            _timer = new Timer(_ => Tick(), null, 0, intervalMs);
        }

        public void Stop()
        {
            var t = _timer;
            _timer = null;
            if (t != null) t.Dispose();
        }

        public static double FallbackBiosVdimmV = double.NaN;
        private static readonly object _lhmLock = new object();
        private static object _lhmComputer;
        private static bool _lhmTriedInit;
        private static bool _lhmAvailable;
        private static bool _lhmInitFailed;
        private static string _lhmError = "";

        public static string SensorEngineDir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"RamTestPro\SensorEngine"); }
        }

        public static bool IsSensorEngineDownloaded
        {
            get { return File.Exists(Path.Combine(SensorEngineDir, "LibreHardwareMonitorLib.dll")); }
        }

        public void Dispose() { Stop(); CloseEmbeddedLhm(); }

        private void Tick()
        {
            try
            {
                var s = ReadOnce(out _source);
                s.Seconds = (DateTime.Now - _start).TotalSeconds;
                s.CumulativeErrors = _errorProvider != null ? _errorProvider() : 0;
                lock (_lock) _samples.Add(s);
                var h = OnSample;
                if (h != null) h(s);
            }
            catch { }
        }

        public static ThermalSample ReadOnce(out string source)
        {
            var s = new ThermalSample { CpuTempC = double.NaN, RamTempC = double.NaN, VcoreV = double.NaN, VdimmV = double.NaN };
            source = "";
            bool gotLive = false;
            if (TryReadHwMonitor("root\\LibreHardwareMonitor", s)) { source = "LibreHardwareMonitor WMI"; gotLive = true; }
            else if (TryReadHwMonitor("root\\OpenHardwareMonitor", s)) { source = "OpenHardwareMonitor WMI"; gotLive = true; }
            else if (TryReadHwInfoSharedMemory(s)) { source = "HWiNFO64 Shared Memory"; gotLive = true; }
            else if (TryReadEmbeddedLhm(s)) { source = "SensorEngine (LibreHardwareMonitorLib)"; gotLive = true; }

            if (!gotLive)
            {
                double t = ReadAcpiThermalZone();
                if (!double.IsNaN(t)) { s.CpuTempC = t; source = "ACPI Thermal Zone (WMI)"; }
                else
                {
                    t = ReadPerfThermalZone();
                    if (!double.IsNaN(t)) { s.CpuTempC = t; source = "Thermal Zone Perf Counter"; }
                }
            }

            if (double.IsNaN(s.VdimmV) && !double.IsNaN(FallbackBiosVdimmV) && FallbackBiosVdimmV >= 0.45)
            {
                s.VdimmV = FallbackBiosVdimmV;
                if (!string.IsNullOrEmpty(source) && !source.Contains("SMBIOS"))
                    source += " + BIOS VDIMM";
            }
            return s;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct HWiNFO_SHM_HDR
        {
            public uint Signature; // 0x53695748 "HWiS"
            public uint Version;
            public uint Revision;
            public long PollTime;
            public uint OffsetOfSensorSection;
            public uint SizeOfSensorElement;
            public uint NumSensorElements;
            public uint OffsetOfReadingSection;
            public uint SizeOfReadingElement;
            public uint NumReadingElements;
        }

        private static string ReadFixedAscii(MemoryMappedViewAccessor acc, long offset, int maxBytes)
        {
            byte[] b = new byte[maxBytes];
            acc.ReadArray(offset, b, 0, maxBytes);
            int zero = Array.IndexOf(b, (byte)0);
            if (zero >= 0) return Encoding.ASCII.GetString(b, 0, zero).Trim();
            return Encoding.ASCII.GetString(b).Trim();
        }

        private static bool TryReadHwInfoSharedMemory(ThermalSample s)
        {
            string[] names = { @"Global\HWiNFO_SENS_SM2", "HWiNFO_SENS_SM2" };
            for (int n = 0; n < names.Length; n++)
            {
                try
                {
                    using (var mmf = MemoryMappedFile.OpenExisting(names[n], MemoryMappedFileRights.Read))
                    using (var acc = mmf.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read))
                    {
                        HWiNFO_SHM_HDR hdr;
                        acc.Read(0, out hdr);
                        if (hdr.Signature != 0x53695748U || hdr.NumReadingElements == 0 || hdr.SizeOfReadingElement < 312) continue;

                        uint maxElems = Math.Min(1024U, hdr.NumReadingElements);
                        bool gotAny = false;
                        for (uint i = 0; i < maxElems; i++)
                        {
                            long baseOff = (long)hdr.OffsetOfReadingSection + (long)i * hdr.SizeOfReadingElement;
                            int rType = acc.ReadInt32(baseOff);
                            // LabelOrig starts at +12 (128B), LabelUser at +140 (128B), Unit at +268 (16B), Value (double) at +284
                            string label = (ReadFixedAscii(acc, baseOff + 140, 128) + " " + ReadFixedAscii(acc, baseOff + 12, 128)).ToUpperInvariant();
                            double val = acc.ReadDouble(baseOff + 284);
                            if (double.IsNaN(val) || double.IsInfinity(val)) continue;

                            if (rType == 1) // SENSOR_TYPE_TEMP
                            {
                                if (label.Contains("DIMM") || label.Contains("SPD") || label.Contains("MEMORY") || label.Contains("DDR"))
                                {
                                    if (val > 5 && val < 120 && (double.IsNaN(s.RamTempC) || val > s.RamTempC)) { s.RamTempC = val; gotAny = true; }
                                }
                                else if (label.Contains("CPU PACKAGE") || label.Contains("TCTL") || label.Contains("CORE MAX") || label.Contains("IA CORES"))
                                {
                                    if (val > 5 && val < 130) { s.CpuTempC = val; gotAny = true; }
                                }
                            }
                            else if (rType == 2) // SENSOR_TYPE_VOLT
                            {
                                if (label.Contains("VCORE") || label.Contains("CPU CORE") || label.Contains("CORE VID"))
                                {
                                    if (val > 0.2 && val < 2.5 && double.IsNaN(s.VcoreV)) { s.VcoreV = val; gotAny = true; }
                                }
                                else if (label.Contains("DRAM") || label.Contains("DIMM") || label.Contains("VDDQ") || label.Contains("VDD"))
                                {
                                    if (val > 0.5 && val < 2.5 && double.IsNaN(s.VdimmV)) { s.VdimmV = val; gotAny = true; }
                                }
                            }
                        }
                        if (gotAny) return true;
                    }
                }
                catch { }
            }
            return false;
        }

        private static bool TryReadEmbeddedLhm(ThermalSample s)
        {
            lock (_lhmLock)
            {
                if (_lhmInitFailed) return false;
                if (!IsSensorEngineDownloaded) return false;

                try
                {
                    if (!_lhmTriedInit)
                    {
                        _lhmTriedInit = true;
                        string dllPath = Path.Combine(SensorEngineDir, "LibreHardwareMonitorLib.dll");
                        Assembly asm = Assembly.LoadFrom(dllPath);
                        Type compType = asm.GetType("LibreHardwareMonitor.Hardware.Computer");
                        if (compType == null) { _lhmInitFailed = true; return false; }
                        _lhmComputer = Activator.CreateInstance(compType);
                        Action<string, bool> setProp = (pn, pv) =>
                        {
                            PropertyInfo pi = compType.GetProperty(pn);
                            if (pi != null && pi.CanWrite) pi.SetValue(_lhmComputer, pv, null);
                        };
                        setProp("IsCpuEnabled", true);
                        setProp("IsMemoryEnabled", true);
                        setProp("IsMotherboardEnabled", true);
                        MethodInfo openMi = compType.GetMethod("Open");
                        if (openMi != null) openMi.Invoke(_lhmComputer, null);
                        _lhmAvailable = true;
                    }
                    if (!_lhmAvailable || _lhmComputer == null) return false;

                    Type ct = _lhmComputer.GetType();
                    object hwListObj = ct.GetProperty("Hardware").GetValue(_lhmComputer, null);
                    var hwEnum = hwListObj as System.Collections.IEnumerable;
                    if (hwEnum == null) return false;

                    bool any = false;
                    Action<object> scanHw = null;
                    scanHw = hw =>
                    {
                        if (hw == null) return;
                        Type ht = hw.GetType();
                        MethodInfo upd = ht.GetMethod("Update");
                        if (upd != null) upd.Invoke(hw, null);
                        string hwTypeName = Convert.ToString(ht.GetProperty("HardwareType").GetValue(hw, null)).ToUpperInvariant();
                        var sensors = ht.GetProperty("Sensors").GetValue(hw, null) as System.Collections.IEnumerable;
                        if (sensors != null)
                        {
                            foreach (object sen in sensors)
                            {
                                Type st = sen.GetType();
                                string sType = Convert.ToString(st.GetProperty("SensorType").GetValue(sen, null));
                                string sName = (Convert.ToString(st.GetProperty("Name").GetValue(sen, null)) ?? "").ToUpperInvariant();
                                object valObj = st.GetProperty("Value").GetValue(sen, null);
                                if (valObj == null) continue;
                                double val = Convert.ToDouble(valObj);
                                if (sType == "Temperature")
                                {
                                    if (hwTypeName.Contains("MEMORY") || sName.Contains("DIMM") || sName.Contains("SPD") || sName.Contains("MEMORY"))
                                    {
                                        if (val > 5 && val < 120 && (double.IsNaN(s.RamTempC) || val > s.RamTempC)) { s.RamTempC = val; any = true; }
                                    }
                                    else if (hwTypeName.Contains("CPU") && (sName.Contains("PACKAGE") || sName.Contains("TCTL") || double.IsNaN(s.CpuTempC)))
                                    {
                                        if (val > 5 && val < 130) { s.CpuTempC = val; any = true; }
                                    }
                                }
                                else if (sType == "Voltage")
                                {
                                    if ((hwTypeName.Contains("CPU") || hwTypeName.Contains("SUPERIO")) && (sName.Contains("VCORE") || sName.Contains("CPU CORE") || sName.Contains("CORE VID")))
                                    {
                                        if (double.IsNaN(s.VcoreV) && val > 0.2 && val < 2.5) { s.VcoreV = val; any = true; }
                                    }
                                    else if (sName.Contains("DRAM") || sName.Contains("DIMM") || sName.Contains("VDDQ") || sName.Contains("VDD"))
                                    {
                                        if (double.IsNaN(s.VdimmV) && val > 0.5 && val < 2.5) { s.VdimmV = val; any = true; }
                                    }
                                }
                            }
                        }
                        var subs = ht.GetProperty("SubHardware").GetValue(hw, null) as System.Collections.IEnumerable;
                        if (subs != null) foreach (object sh in subs) scanHw(sh);
                    };

                    foreach (object hw in hwEnum) scanHw(hw);
                    return any && (!double.IsNaN(s.CpuTempC) || !double.IsNaN(s.RamTempC));
                }
                catch (Exception ex)
                {
                    _lhmError = ex.Message;
                    _lhmInitFailed = true;
                    return false;
                }
            }
        }

        public static void CloseEmbeddedLhm()
        {
            lock (_lhmLock)
            {
                try
                {
                    if (_lhmComputer != null)
                    {
                        MethodInfo closeMi = _lhmComputer.GetType().GetMethod("Close");
                        if (closeMi != null) closeMi.Invoke(_lhmComputer, null);
                    }
                }
                catch { }
                _lhmComputer = null;
            }
        }

        public static async Task<string> InstallAndEnableSensorEngineAsync(Action<string> onProgress)
        {
            return await Task.Run(() =>
            {
                try
                {
                    try { ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072; } catch { }
                    Directory.CreateDirectory(SensorEngineDir);
                    if (!IsSensorEngineDownloaded)
                    {
                        if (onProgress != null) onProgress("⏳ Đang tìm bản LibreHardwareMonitor mới nhất từ GitHub...");
                        var req = (HttpWebRequest)WebRequest.Create("https://api.github.com/repos/LibreHardwareMonitor/LibreHardwareMonitor/releases/latest");
                        req.UserAgent = "RamTestPro/" + Updater.CurrentVersion;
                        req.Timeout = 12000;
                        string json;
                        using (var resp = (HttpWebResponse)req.GetResponse())
                        using (var sr = new StreamReader(resp.GetResponseStream()))
                            json = sr.ReadToEnd();

                        var m = Regex.Match(json, "\"browser_download_url\"\\s*:\\s*\"([^\"]+\\.zip)\"", RegexOptions.IgnoreCase);
                        if (!m.Success)
                            return "Không tìm thấy gói .zip phát hành của LibreHardwareMonitor trên GitHub.";

                        string zipUrl = m.Groups[1].Value;
                        string tmpZip = Path.Combine(Path.GetTempPath(), "lhm_" + Guid.NewGuid().ToString("N").Substring(0, 6) + ".zip");
                        if (onProgress != null) onProgress("⏳ Đang tải SensorEngine (~5 MB) về máy...");
                        using (var wc = new WebClient())
                        {
                            wc.Headers.Add("User-Agent", "RamTestPro/" + Updater.CurrentVersion);
                            wc.DownloadFile(zipUrl, tmpZip);
                        }

                        if (onProgress != null) onProgress("⏳ Đang giải nén LibreHardwareMonitorLib.dll...");
                        using (var arc = ZipFile.OpenRead(tmpZip))
                        {
                            foreach (var ent in arc.Entries)
                            {
                                string nm = ent.Name;
                                if (nm.Equals("LibreHardwareMonitorLib.dll", StringComparison.OrdinalIgnoreCase)
                                    || nm.Equals("HidSharp.dll", StringComparison.OrdinalIgnoreCase))
                                {
                                    ent.ExtractToFile(Path.Combine(SensorEngineDir, nm), true);
                                }
                            }
                        }
                        try { File.Delete(tmpZip); } catch { }
                    }

                    lock (_lhmLock) { _lhmInitFailed = false; _lhmTriedInit = false; _lhmAvailable = false; }
                    string src;
                    var smp = ReadOnce(out src);
                    if (!double.IsNaN(smp.RamTempC) || !double.IsNaN(smp.CpuTempC))
                        return string.Format("✓ Đã kích hoạt SensorEngine! Nguồn: {0} | CPU: {1} | RAM: {2}",
                            src,
                            double.IsNaN(smp.CpuTempC) ? "--" : string.Format("{0:0.0}°C", smp.CpuTempC),
                            double.IsNaN(smp.RamTempC) ? "N/A (HVCI hoặc không có chip TSOD)" : string.Format("{0:0.0}°C", smp.RamTempC));
                    if (!string.IsNullOrEmpty(_lhmError))
                        return "⚠ Đã tải SensorEngine nhưng Windows Kernel Isolation (HVCI) chặn driver đọc nhiệt trực tiếp: " + _lhmError + "\nMẹo: Tạm tắt Memory Integrity hoặc mở HWiNFO64.";
                    return "✓ Đã nạp SensorEngine vào " + SensorEngineDir;
                }
                catch (Exception ex)
                {
                    return "Không cài được SensorEngine: " + ex.Message;
                }
            });
        }

        private static bool TryReadHwMonitor(string ns, ThermalSample s)
        {
            try
            {
                var scope = new ManagementScope(ns);
                scope.Connect();
                using (var q = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT Name, SensorType, Value, Identifier FROM Sensor")))
                using (var col = q.Get())
                {
                    bool any = false;
                    double cpuPkg = double.NaN, cpuAny = double.NaN;
                    foreach (ManagementObject mo in col)
                    {
                        string type = Convert.ToString(mo["SensorType"]);
                        string name = (Convert.ToString(mo["Name"]) ?? "").ToUpperInvariant();
                        string id = (Convert.ToString(mo["Identifier"]) ?? "").ToUpperInvariant();
                        double val = Convert.ToDouble(mo["Value"]);
                        any = true;
                        if (type == "Temperature")
                        {
                            if (id.Contains("CPU") || id.Contains("INTELCPU") || id.Contains("AMDCPU"))
                            {
                                if (name.Contains("PACKAGE") || name.Contains("TCTL") || name.Contains("TDIE")) cpuPkg = val;
                                else if (double.IsNaN(cpuAny) || val > cpuAny) cpuAny = val;
                            }
                            else if (id.Contains("RAM") || id.Contains("MEMORY") || name.Contains("DIMM") || name.Contains("MEMORY"))
                            {
                                if (double.IsNaN(s.RamTempC) || val > s.RamTempC) s.RamTempC = val;
                            }
                        }
                        else if (type == "Voltage")
                        {
                            if (name.Contains("VCORE") || name.Contains("CPU CORE") || name == "CORE (SVI2 TFN)" || name.Contains("CORE VID")) { if (double.IsNaN(s.VcoreV)) s.VcoreV = val; }
                            else if (name.Contains("DRAM") || name.Contains("DIMM") || name.Contains("VDD") || name.Contains("MEMORY")) { if (double.IsNaN(s.VdimmV)) s.VdimmV = val; }
                        }
                    }
                    s.CpuTempC = !double.IsNaN(cpuPkg) ? cpuPkg : cpuAny;
                    return any && (!double.IsNaN(s.CpuTempC) || !double.IsNaN(s.RamTempC));
                }
            }
            catch { return false; }
        }

        private static double ReadAcpiThermalZone()
        {
            try
            {
                using (var q = new ManagementObjectSearcher("root\\WMI", "SELECT CurrentTemperature FROM MSAcpi_ThermalZoneTemperature"))
                using (var col = q.Get())
                {
                    double max = double.NaN;
                    foreach (ManagementObject mo in col)
                    {
                        double c = Convert.ToDouble(mo["CurrentTemperature"]) / 10.0 - 273.15;
                        if (c > 0 && c < 130 && (double.IsNaN(max) || c > max)) max = c;
                    }
                    return max;
                }
            }
            catch { return double.NaN; }
        }

        private static double ReadPerfThermalZone()
        {
            try
            {
                using (var q = new ManagementObjectSearcher("root\\CIMV2", "SELECT Temperature FROM Win32_PerfFormattedData_Counters_ThermalZoneInformation"))
                using (var col = q.Get())
                {
                    double max = double.NaN;
                    foreach (ManagementObject mo in col)
                    {
                        double k = Convert.ToDouble(mo["Temperature"]);
                        double c = k > 200 ? k - 273.15 : k;
                        if (c > 0 && c < 130 && (double.IsNaN(max) || c > max)) max = c;
                    }
                    return max;
                }
            }
            catch { return double.NaN; }
        }

        private static void MinMax(double v, ref double mn, ref double mx)
        {
            if (double.IsNaN(v)) return;
            if (double.IsNaN(mn) || v < mn) mn = v;
            if (double.IsNaN(mx) || v > mx) mx = v;
        }

        /// <summary>Distinguishes heat-induced (marginal) faults from hard (dead cell/chip) faults.</summary>
        public static ThermalAnalysis Analyze(List<ThermalSample> samples, string source)
        {
            var a = new ThermalAnalysis { Source = string.IsNullOrEmpty(source) ? "Không có cảm biến" : source };
            if (samples == null || samples.Count == 0) return a;
            a.SampleCount = samples.Count;
            foreach (var s in samples)
            {
                MinMax(s.CpuTempC, ref a.CpuMin, ref a.CpuMax);
                MinMax(s.RamTempC, ref a.RamMin, ref a.RamMax);
                MinMax(s.VcoreV, ref a.VcoreMin, ref a.VcoreMax);
                MinMax(s.VdimmV, ref a.VdimmMin, ref a.VdimmMax);
            }

            long totalErr = samples[samples.Count - 1].CumulativeErrors;
            double duration = Math.Max(1, samples[samples.Count - 1].Seconds);
            Func<ThermalSample, double> temp = x => !double.IsNaN(x.RamTempC) ? x.RamTempC : x.CpuTempC;
            double tMin = !double.IsNaN(a.RamMin) ? a.RamMin : a.CpuMin;
            double tMax = !double.IsNaN(a.RamMax) ? a.RamMax : a.CpuMax;
            bool hasTemp = !double.IsNaN(tMin) && !double.IsNaN(tMax);

            for (int i = 0; i < samples.Count; i++)
            {
                if (samples[i].CumulativeErrors > 0)
                {
                    a.FirstErrorSec = samples[i].Seconds;
                    a.FirstErrorTemp = temp(samples[i]);
                    break;
                }
            }

            if (totalErr == 0)
            {
                a.Classification = "Ổn định nhiệt";
                a.ClassColor = "ok";
                a.Verdict = hasTemp
                    ? string.Format("0 lỗi trong suốt dải nhiệt {0:0}–{1:0}°C → RAM ổn định cả khi nóng.", tMin, tMax)
                    : "0 lỗi. (Máy không cung cấp cảm biến nhiệt qua WMI — chạy kèm LibreHardwareMonitor để có biểu đồ nhiệt.)";
                return a;
            }

            if (!hasTemp)
            {
                a.Classification = "Không đủ cảm biến";
                a.ClassColor = "warn";
                a.Verdict = string.Format("Có {0} lỗi nhưng không đọc được nhiệt độ. Mở LibreHardwareMonitor (bật WMI) rồi test lại để phân biệt lỗi nóng / lỗi chết.", totalErr);
                return a;
            }

            // Error rate in coolest third vs hottest third of the temperature range
            double span = Math.Max(0.5, tMax - tMin);
            double coolLimit = tMin + span / 3.0, hotLimit = tMax - span / 3.0;
            double coolErr = 0, coolTime = 0, hotErr = 0, hotTime = 0;
            for (int i = 1; i < samples.Count; i++)
            {
                double dt = samples[i].Seconds - samples[i - 1].Seconds;
                double de = samples[i].CumulativeErrors - samples[i - 1].CumulativeErrors;
                double t = temp(samples[i]);
                if (double.IsNaN(t)) continue;
                if (t <= coolLimit) { coolErr += de; coolTime += dt; }
                else if (t >= hotLimit) { hotErr += de; hotTime += dt; }
            }
            double coolRate = coolTime > 0 ? coolErr / coolTime : 0;
            double hotRate = hotTime > 0 ? hotErr / hotTime : 0;
            bool earlyFirstError = a.FirstErrorSec >= 0 && (a.FirstErrorSec <= Math.Max(30, duration * 0.10) || (!double.IsNaN(a.FirstErrorTemp) && a.FirstErrorTemp <= coolLimit));

            if (span >= 4 && hotRate > 0 && (coolRate == 0 || hotRate >= coolRate * 3) && !earlyFirstError)
            {
                a.Classification = "Lỗi do NHIỆT (marginal)";
                a.ClassColor = "warn";
                a.Verdict = string.Format("Lỗi đầu tiên xuất hiện ở {0:0}°C (sau {1:0}s), tốc độ lỗi khi nóng {2:0.00}/s gấp {3} lần khi nguội → chip yếu/biên timing. Hướng xử lý: vệ sinh, dán tản nhiệt RAM, nới tRFC/hạ bus hoặc tăng nhẹ VDIMM; nếu vẫn lỗi thì thay chip.",
                    a.FirstErrorTemp, a.FirstErrorSec, hotRate, coolRate > 0 ? (hotRate / coolRate).ToString("0.0") : "∞");
            }
            else if (earlyFirstError)
            {
                a.Classification = "Lỗi CỨNG (chip/cell chết)";
                a.ClassColor = "err";
                a.Verdict = string.Format("Lỗi xuất hiện ngay từ đầu khi RAM còn nguội ({0:0}°C, sau {1:0}s) và không phụ thuộc nhiệt → hỏng cell/chip vật lý. Hướng xử lý: thay chip lane bị đỏ hoặc khóa trang PFN bằng bcdedit {{badmemory}}.",
                    a.FirstErrorTemp, a.FirstErrorSec);
            }
            else
            {
                a.Classification = "Hỗn hợp / Chưa rõ";
                a.ClassColor = "warn";
                a.Verdict = string.Format("Lỗi phân bố không rõ theo nhiệt (nguội {0:0.00}/s · nóng {1:0.00}/s, dải {2:0}–{3:0}°C). Nên burn-in lâu hơn (∞) để có đủ mẫu.", coolRate, hotRate, tMin, tMax);
            }
            return a;
        }

        /// <summary>Downsamples to at most maxPoints evenly spaced samples (keeps last).</summary>
        public static List<ThermalSample> Downsample(List<ThermalSample> src, int maxPoints)
        {
            if (src == null || src.Count <= maxPoints) return src ?? new List<ThermalSample>();
            var r = new List<ThermalSample>();
            double step = (double)(src.Count - 1) / (maxPoints - 1);
            for (int i = 0; i < maxPoints; i++) r.Add(src[(int)Math.Round(i * step)]);
            return r;
        }

        /// <summary>Synthetic heat-induced fault profile for demo/verification.</summary>
        public static List<ThermalSample> CreateDemoHeatFault()
        {
            var list = new List<ThermalSample>();
            long err = 0;
            for (int i = 0; i <= 60; i++)
            {
                double t = 42 + 40 * (1 - Math.Exp(-i / 18.0));
                if (t > 76) err += (long)((t - 76) * 1.5) + 1;
                list.Add(new ThermalSample { Seconds = i * 10, CpuTempC = t + 6, RamTempC = t, VcoreV = 1.18 + (i % 5) * 0.004, VdimmV = 1.10, CumulativeErrors = err });
            }
            return list;
        }
    }
}
