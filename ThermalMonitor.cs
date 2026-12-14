using System;
using System.Collections.Generic;
using System.Management;
using System.Threading;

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

        public void Dispose() { Stop(); }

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
            if (TryReadHwMonitor("root\\LibreHardwareMonitor", s)) { source = "LibreHardwareMonitor"; return s; }
            if (TryReadHwMonitor("root\\OpenHardwareMonitor", s)) { source = "OpenHardwareMonitor"; return s; }
            double t = ReadAcpiThermalZone();
            if (!double.IsNaN(t)) { s.CpuTempC = t; source = "ACPI Thermal Zone (WMI)"; return s; }
            t = ReadPerfThermalZone();
            if (!double.IsNaN(t)) { s.CpuTempC = t; source = "Thermal Zone Perf Counter"; return s; }
            return s;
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
