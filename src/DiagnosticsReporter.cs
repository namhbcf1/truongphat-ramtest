using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace RamTestPro
{
    public class ShareReportResult
    {
        public bool Success;
        public string Code;
        public string Url;
        public string EditToken;
        public string Error;
    }

    public class SerialHistoryMatch
    {
        public string Serial;
        public string ShareCode;
        public string Part;
        public string Mfg;
        public string Model;
        public long TotalErrors;
        public string BadChips;
        public long CreatedAt;
    }

    public class FullReportContext
    {
        public string CaseId;
        public string RunStatus; // PASS, FAIL, WHEA, STOPPED
        public string ModeName;
        public SystemMachineInfo Machine;
        public MemoryStatusInfo Memory;
        public List<RamStickInfo> Sticks;
        public FaultDiagnosis Diagnosis;
        public WheaErrorSummary Whea;
        public IReadOnlyList<RamErrorRecord> Errors;
        public IReadOnlyList<PatternRunResult> Patterns;
        public BenchmarkResult Benchmark;
        public List<LatencyPoint> Latency;
        public ulong TestedMB;
        public double CoveragePct;
        public long ReclaimedMB;
        public double AvgSpeedMBps;
        public double DurationSeconds;
        public bool UsedAwe;
        public SpdDecodeResult SpdDump;
        public DimmLocateResult DimmLocate;
        public ThermalAnalysis ThermalSummary;
        public List<ThermalSample> ThermalSamples;
        public BsodHistoryReport BsodReport;
        public GpuStressPassResult GpuStress;
        public string RepairState = "";
        public string TechNote = "";
    }

    /// <summary>
    /// Dedicated Cloudflare Worker client (https://ramtestpro-reports.bangachieu2.workers.dev)
    /// with Offline Queues for BOTH events AND full test reports + Online Shareable HTML (/r/TP-XXXXXX).
    /// Disable telemetry with RAMTESTPRO_NO_TELEMETRY=1.
    /// </summary>
    public static class DiagnosticsReporter
    {
        public const string BaseUrl = "https://ramtestpro-reports.bangachieu2.workers.dev";
        public const string CollectorUrl = BaseUrl + "/v1/events";
        public const string ReportsUrl = BaseUrl + "/v1/reports";
        public const string DashboardUrl = BaseUrl + "/";
        public const string AppVersion = "2.9.0";

        private static int _osBuild = 0;
        private static string _model;
        private static string _board;
        private static string _cpu;
        private static string _ram;
        private static bool _specsLoaded;
        private static readonly object _queueLock = new object();

        static DiagnosticsReporter()
        {
            try { ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072; } catch { }
        }

        public static string OverrideDataDir = "";

        private static string DataDir
        {
            get
            {
                string dir = !string.IsNullOrEmpty(OverrideDataDir)
                    ? OverrideDataDir
                    : (HardwareInfo.DetectWinPe()
                        ? AppDomain.CurrentDomain.BaseDirectory
                        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RamTestPro"));
                try { Directory.CreateDirectory(dir); } catch { }
                return dir;
            }
        }

        private static string EventQueuePath { get { return Path.Combine(DataDir, "pending_events.jsonl"); } }
        private static string ReportQueuePath { get { return Path.Combine(DataDir, "pending_reports.jsonl"); } }

        private static void EnsureSpecs()
        {
            if (_specsLoaded) return;
            _specsLoaded = true;

            try
            {
                using (var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                {
                    if (key != null)
                    {
                        int b;
                        if (int.TryParse(key.GetValue("CurrentBuild") as string, out b) && b >= 0 && b < 1000000)
                            _osBuild = b;
                    }
                }
            }
            catch { }

            string sysProd = ReadReg(@"HARDWARE\DESCRIPTION\System\BIOS", "SystemProductName");
            string boardProd = ReadReg(@"HARDWARE\DESCRIPTION\System\BIOS", "BaseBoardProduct");
            var machine = HardwareInfo.GetMachineInfo();
            var mem = HardwareInfo.GetMemoryStatus();
            var sticks = HardwareInfo.GetSmbiosRamSticks();

            string ramType = sticks.Count > 0 ? sticks[0].MemoryType : "RAM";
            int speed = sticks.Count > 0 ? sticks[0].SpeedMHz : 0;
            string ramRaw = speed > 0
                ? string.Format("{0:0}GB {1} {2}MT/s", Math.Round(mem.TotalGB), ramType, speed)
                : string.Format("{0:0}GB {1}", Math.Round(mem.TotalGB), ramType);

            _model = CleanText(string.IsNullOrWhiteSpace(sysProd) ? "Windows PC" : sysProd, 64, "Windows PC");
            _board = CleanText(string.IsNullOrWhiteSpace(boardProd) ? "Unknown" : boardProd, 64, "Unknown");
            _cpu = CleanText(machine.CpuName, 80, "Unknown CPU");
            _ram = CleanText(ramRaw, 48, "Unknown RAM");
        }

        private static string ReadReg(string subKey, string valueName)
        {
            try
            {
                using (var k = Registry.LocalMachine.OpenSubKey(subKey))
                    return k != null ? (k.GetValue(valueName) as string ?? "").Trim() : "";
            }
            catch { return ""; }
        }

        private static string CleanText(string raw, int maxLen, string fallback)
        {
            string s = Regex.Replace(raw ?? "", @"[\x00-\x08\x0b\x0c\x0e-\x1f\r\n]+", " ").Trim();
            if (s.Length > maxLen) s = s.Substring(0, maxLen).Trim();
            return string.IsNullOrEmpty(s) ? fallback : s;
        }

        private static string JsonEscape(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "").Replace("\n", "\\n").Replace("\t", " ");
        }

        private static string RandomHex32()
        {
            byte[] b = new byte[16];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(b);
            var sb = new StringBuilder(32);
            for (int i = 0; i < b.Length; i++) sb.Append(b[i].ToString("x2"));
            return sb.ToString();
        }

        private static bool PostRawJson(string url, string json, out string statusMessage, out string responseBody)
        {
            statusMessage = "";
            responseBody = "";
            try
            {
                var req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = "POST";
                req.ContentType = "application/json";
                req.UserAgent = "RamTestPro/" + AppVersion;
                req.Timeout = 10000;
                req.ReadWriteTimeout = 10000;

                byte[] bytes = Encoding.UTF8.GetBytes(json);
                req.ContentLength = bytes.Length;
                using (var stream = req.GetRequestStream())
                    stream.Write(bytes, 0, bytes.Length);

                using (var resp = (HttpWebResponse)req.GetResponse())
                {
                    int status = (int)resp.StatusCode;
                    statusMessage = "HTTP " + status;
                    using (var sr = new StreamReader(resp.GetResponseStream()))
                        responseBody = sr.ReadToEnd();
                    return status >= 200 && status < 300;
                }
            }
            catch (WebException wex)
            {
                var r = wex.Response as HttpWebResponse;
                statusMessage = r != null ? ("HTTP " + (int)r.StatusCode) : wex.Message;
                return false;
            }
            catch (Exception ex)
            {
                statusMessage = ex.Message;
                return false;
            }
        }

        private static void EnqueueLine(string path, string payload, long maxBytes)
        {
            lock (_queueLock)
            {
                try
                {
                    if (File.Exists(path) && new FileInfo(path).Length > maxBytes) return;
                    File.AppendAllText(path, payload + "\n", Encoding.UTF8);
                }
                catch { }
            }
        }

        private static void FlushQueueFile(string path, string endpointUrl)
        {
            lock (_queueLock)
            {
                try
                {
                    if (!File.Exists(path)) return;
                    var lines = File.ReadAllLines(path, Encoding.UTF8);
                    if (lines.Length == 0) { File.Delete(path); return; }
                    var remaining = new List<string>();
                    bool stop = false;
                    foreach (var ln in lines)
                    {
                        string trimmed = (ln ?? "").Trim();
                        if (trimmed.Length == 0) continue;
                        if (stop) { remaining.Add(trimmed); continue; }
                        string st, body;
                        if (!PostRawJson(endpointUrl, trimmed, out st, out body))
                        {
                            if (!st.Contains("HTTP 400")) { remaining.Add(trimmed); stop = true; }
                        }
                    }
                    if (remaining.Count == 0) File.Delete(path);
                    else File.WriteAllLines(path, remaining, Encoding.UTF8);
                }
                catch { }
            }
        }

        public static void FlushOfflineQueueAsync()
        {
            if (Environment.GetEnvironmentVariable("RAMTESTPRO_NO_TELEMETRY") == "1") return;
            Task.Run(() =>
            {
                FlushQueueFile(EventQueuePath, CollectorUrl);
                FlushQueueFile(ReportQueuePath, ReportsUrl);
            });
        }

        public static List<string> SyncUsbPendingReports(out int uploaded, out int failed)
        {
            uploaded = 0;
            failed = 0;
            var urls = new List<string>();
            if (Environment.GetEnvironmentVariable("RAMTESTPRO_NO_TELEMETRY") == "1") return urls;

            var queues = WinPeBuilder.FindPendingUsbQueues();
            foreach (string qPath in queues)
            {
                lock (_queueLock)
                {
                    try
                    {
                        if (!File.Exists(qPath)) continue;
                        var lines = File.ReadAllLines(qPath, Encoding.UTF8);
                        var rem = new List<string>();
                        foreach (string ln in lines)
                        {
                            string t = (ln ?? "").Trim();
                            if (t.Length == 0) continue;
                            string st, resp;
                            if (PostRawJson(ReportsUrl, t, out st, out resp))
                            {
                                uploaded++;
                                var mUrl = Regex.Match(resp, "\"url\"\\s*:\\s*\"([^\"]+)\"");
                                if (mUrl.Success) urls.Add(mUrl.Groups[1].Value);
                            }
                            else
                            {
                                if (!st.Contains("HTTP 400")) { rem.Add(t); failed++; }
                            }
                        }
                        if (rem.Count == 0) File.Delete(qPath);
                        else File.WriteAllLines(qPath, rem, Encoding.UTF8);
                    }
                    catch { failed++; }
                }
            }
            return urls;
        }

        public static bool SendSync(
            string code,
            string detail,
            int lineNumber,
            out string statusMessage,
            string chipLanes = "",
            long ramErrors = 0,
            int wheaErrors = 0,
            int healthScore = 100,
            bool aweActive = false,
            bool queueOnFailure = true)
        {
            statusMessage = "";
            if (Environment.GetEnvironmentVariable("RAMTESTPRO_NO_TELEMETRY") == "1")
            {
                statusMessage = "Telemetry disabled";
                return false;
            }

            EnsureSpecs();
            int safeLine = (lineNumber > 0 && lineNumber <= 10000000) ? lineNumber : 0;
            long unixNow = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
            long safeRamErr = Math.Max(0L, Math.Min(100000000L, ramErrors));
            int safeWhea = Math.Max(0, Math.Min(1000000, wheaErrors));
            int safeHealth = Math.Max(0, Math.Min(100, healthScore));

            string payload = string.Format(
                "{{\"id\":\"{0}\",\"code\":\"{1}\",\"version\":\"{2}\",\"build\":{3},\"model\":\"{4}\",\"cpu\":\"{5}\",\"ram\":\"{6}\",\"board\":\"{7}\",\"chip_lanes\":\"{8}\",\"ram_errors\":{9},\"whea_errors\":{10},\"health_score\":{11},\"awe_active\":{12},\"cache_bypass\":{13},\"detail\":\"{14}\",\"at\":{15},\"line\":{16}}}",
                RandomHex32(),
                JsonEscape(code),
                AppVersion,
                _osBuild,
                JsonEscape(_model),
                JsonEscape(_cpu),
                JsonEscape(_ram),
                JsonEscape(_board),
                JsonEscape(CleanText(chipLanes, 32, "")),
                safeRamErr,
                safeWhea,
                safeHealth,
                aweActive ? 1 : 0,
                NativeMemoryOps.IsNativeAvailable ? 1 : 0,
                JsonEscape(CleanText(detail, 380, "")),
                unixNow,
                safeLine
            );

            string body;
            bool ok = PostRawJson(CollectorUrl, payload, out statusMessage, out body);
            if (!ok && queueOnFailure && !statusMessage.Contains("HTTP 400"))
                EnqueueLine(EventQueuePath, payload, 65536);
            return ok;
        }

        public static void ReportAsync(string code, string detail, int lineNumber = 0)
        {
            Task.Run(() =>
            {
                string msg;
                SendSync(code, detail, lineNumber, out msg);
            });
        }

        public static void ReportRamDiagnosisAsync(FaultDiagnosis diag, WheaErrorSummary whea, bool usedAwe)
        {
            if (diag == null) return;
            int wheaCnt = whea != null ? whea.TotalEvents : 0;
            if (diag.TotalErrors == 0 && wheaCnt == 0) return;

            var lanes = new List<string>();
            for (int i = 0; i < 8; i++)
                if (diag.LaneErrorCounts[i] > 0) lanes.Add("C" + (i + 1));

            string code = diag.TotalErrors > 0 ? "ram_fault" : "whea_fault";
            string detail = diag.FaultClassification + " | " + diag.Verdict;
            Task.Run(() =>
            {
                string msg;
                SendSync(code, detail, 0, out msg, string.Join(",", lanes), diag.TotalErrors, wheaCnt, diag.HealthScore, usedAwe);
            });
        }

        public static async Task<ShareReportResult> UploadFullReportAsync(FullReportContext ctx, bool queueIfOffline = true)
        {
            if (Environment.GetEnvironmentVariable("RAMTESTPRO_NO_TELEMETRY") == "1")
                return new ShareReportResult { Success = false, Error = "Telemetry disabled" };

            return await Task.Run(() =>
            {
                EnsureSpecs();
                var inv = CultureInfo.InvariantCulture;
                var diag = ctx.Diagnosis;
                var sb = new StringBuilder();
                sb.Append("{");
                sb.AppendFormat(inv, "\"case_id\":\"{0}\",", JsonEscape(CleanText(ctx.CaseId, 64, "")));
                sb.AppendFormat(inv, "\"run_status\":\"{0}\",", JsonEscape(CleanText(ctx.RunStatus, 16, "PASS")));
                sb.AppendFormat(inv, "\"mode\":\"{0}\",", JsonEscape(CleanText(ctx.ModeName, 48, "MAX 100%")));
                sb.AppendFormat(inv, "\"version\":\"{0}\",", AppVersion);
                sb.AppendFormat(inv, "\"model\":\"{0}\",", JsonEscape(_model));
                sb.AppendFormat(inv, "\"cpu\":\"{0}\",", JsonEscape(_cpu));
                sb.AppendFormat(inv, "\"os\":\"{0}\",", JsonEscape(CleanText(ctx.Machine != null ? ctx.Machine.OsVersion : "", 64, "Windows")));
                sb.AppendFormat(inv, "\"total_gb\":{0:0.##},", ctx.Memory != null ? ctx.Memory.TotalGB : 0);
                sb.AppendFormat(inv, "\"tested_mb\":{0},", ctx.TestedMB);
                sb.AppendFormat(inv, "\"coverage_pct\":{0:0.0},", ctx.CoveragePct);
                sb.AppendFormat(inv, "\"reclaimed_mb\":{0},", ctx.ReclaimedMB);
                sb.AppendFormat(inv, "\"avg_speed\":{0:0.0},", ctx.AvgSpeedMBps);
                sb.AppendFormat(inv, "\"duration_sec\":{0:0.0},", ctx.DurationSeconds);
                sb.AppendFormat(inv, "\"awe_active\":{0},", ctx.UsedAwe ? "true" : "false");
                sb.AppendFormat(inv, "\"cache_bypass\":{0},", NativeMemoryOps.IsNativeAvailable ? "true" : "false");
                sb.AppendFormat(inv, "\"on_battery\":{0},", (ctx.Machine != null && ctx.Machine.IsOnBattery) ? "true" : "false");
                sb.AppendFormat(inv, "\"health_score\":{0},", diag != null ? diag.HealthScore : 100);
                sb.AppendFormat(inv, "\"total_errors\":{0},", diag != null ? diag.TotalErrors : 0);
                sb.AppendFormat(inv, "\"whea_errors\":{0},", ctx.Whea != null ? ctx.Whea.TotalEvents : 0);
                sb.AppendFormat(inv, "\"classification\":\"{0}\",", JsonEscape(CleanText(diag != null ? diag.FaultClassification : "", 80, "")));
                sb.AppendFormat(inv, "\"verdict\":\"{0}\",", JsonEscape(CleanText(diag != null ? diag.Verdict : "", 240, "")));

                // Lane errors
                sb.Append("\"lane_errors\":[");
                for (int i = 0; i < 8; i++)
                {
                    if (i > 0) sb.Append(",");
                    sb.Append(diag != null ? diag.LaneErrorCounts[i] : 0);
                }
                sb.Append("],");

                // Bad bits (0..63) for 64-bit Matrix SVG
                sb.Append("\"bad_bits\":[");
                bool firstBit = true;
                ulong mask = diag != null ? diag.CombinedXorMask : 0;
                for (int b = 0; b < 64; b++)
                {
                    if (((mask >> b) & 1UL) != 0)
                    {
                        if (!firstBit) sb.Append(",");
                        sb.Append(b);
                        firstBit = false;
                    }
                }
                sb.Append("],");

                // Details & recommendations
                sb.Append("\"details\":[");
                if (diag != null && diag.Details != null)
                {
                    for (int i = 0; i < Math.Min(12, diag.Details.Count); i++)
                    {
                        if (i > 0) sb.Append(",");
                        sb.AppendFormat("\"{0}\"", JsonEscape(CleanText(diag.Details[i], 180, "")));
                    }
                }
                sb.Append("],\"recommendations\":[");
                if (diag != null && diag.Recommendations != null)
                {
                    for (int i = 0; i < Math.Min(8, diag.Recommendations.Count); i++)
                    {
                        if (i > 0) sb.Append(",");
                        sb.AppendFormat("\"{0}\"", JsonEscape(CleanText(diag.Recommendations[i], 200, "")));
                    }
                }
                sb.Append("],");

                // BadMemoryList script if PFNs found
                string bmScript = (diag != null && diag.FaultyPhysicalPages.Count > 0)
                    ? AweMemoryManager.BuildBadMemoryScript(diag.FaultyPhysicalPages)
                    : "";
                sb.AppendFormat("\"badmemory_script\":\"{0}\",", JsonEscape(bmScript.Length > 2000 ? bmScript.Substring(0, 2000) : bmScript));

                // SPD / SMBIOS integrity warnings
                var spdWarns = HardwareInfo.CheckSmbiosSpdIntegrity(ctx.Memory, ctx.Sticks);
                sb.Append("\"spd_warnings\":[");
                for (int i = 0; i < spdWarns.Count; i++)
                {
                    if (i > 0) sb.Append(",");
                    sb.AppendFormat("\"{0}\"", JsonEscape(CleanText(spdWarns[i], 240, "")));
                }
                sb.Append("],");

                // Optional deep SPD dump analysis from SPD Lab
                if (ctx.SpdDump != null && ctx.SpdDump.ValidFile)
                {
                    var sd = ctx.SpdDump;
                    sb.AppendFormat(inv, "\"spd_dump\":{{\"file\":\"{0}\",\"gen\":\"{1}\",\"mod_type\":\"{2}\",\"mod_mfg\":\"{3}\",\"die_mfg\":\"{4}\",\"part\":\"{5}\",\"serial\":\"{6}\",\"date\":\"{7}\",\"volt\":\"{8}\",\"geom\":\"{9}\",\"timing\":\"{10}\",\"profile\":\"{11}\",\"crc_ok\":{12},\"crc_text\":\"{13}\",\"linter\":[",
                        JsonEscape(CleanText(sd.FileName, 64, "")),
                        JsonEscape(sd.DramGeneration),
                        JsonEscape(sd.ModuleType),
                        JsonEscape(sd.ModuleManufacturer),
                        JsonEscape(sd.DieManufacturer),
                        JsonEscape(sd.PartNumber),
                        JsonEscape(sd.SerialNumber),
                        JsonEscape(sd.ManufacturingDate),
                        JsonEscape(sd.VoltageText),
                        JsonEscape(sd.GeometrySummary),
                        JsonEscape(sd.TimingSummary),
                        JsonEscape(sd.ProfileSummary),
                        sd.AllCrcValid ? "true" : "false",
                        JsonEscape(CleanText(sd.CrcSummaryText, 240, "")));
                    for (int i = 0; i < Math.Min(8, sd.LinterWarnings.Count); i++)
                    {
                        if (i > 0) sb.Append(",");
                        sb.AppendFormat("\"{0}\"", JsonEscape(CleanText(sd.LinterWarnings[i], 220, "")));
                    }
                    sb.Append("]},");
                }

                // Optional Physical -> Channel/Rank/Bank/Row DIMM Locate
                if (ctx.DimmLocate != null)
                {
                    var dl = ctx.DimmLocate;
                    sb.AppendFormat(inv, "\"dimm_locate\":{{\"profile\":\"{0}\",\"applicable\":{1},\"ch_a\":{2},\"ch_b\":{3},\"r0\":{4},\"r1\":{5},\"dom_ch\":{6},\"dom_r\":{7},\"share\":{8:0.00},\"conf\":\"{9}\",\"conf_col\":\"{10}\",\"suspect\":\"{11}\",\"verdict\":\"{12}\"}},",
                        JsonEscape(CleanText(dl.ProfileName, 96, "")),
                        dl.Applicable ? "true" : "false",
                        dl.ChannelCounts[0], dl.ChannelCounts[1],
                        dl.RankCounts[0], dl.RankCounts[1],
                        dl.DominantChannel, dl.DominantRank, dl.DominantShare,
                        JsonEscape(dl.Confidence), JsonEscape(dl.ConfidenceColor),
                        JsonEscape(dl.SuspectStick != null ? (dl.SuspectStick.DeviceLocator + " · " + dl.SuspectStick.Manufacturer + " " + dl.SuspectStick.PartNumber) : ""),
                        JsonEscape(CleanText(dl.Verdict, 240, "")));
                }

                // Optional Thermal & Voltage telemetry (downsampled to <= 40 points)
                if (ctx.ThermalSummary != null)
                {
                    var th = ctx.ThermalSummary;
                    Func<double, string> numOrNull = v => double.IsNaN(v) ? "null" : v.ToString("0.00", inv);
                    sb.AppendFormat(inv, "\"thermal\":{{\"source\":\"{0}\",\"cls\":\"{1}\",\"col\":\"{2}\",\"verdict\":\"{3}\",\"cpu_min\":{4},\"cpu_max\":{5},\"ram_min\":{6},\"ram_max\":{7},\"vcore_max\":{8},\"vdimm_max\":{9},\"pts\":[",
                        JsonEscape(CleanText(th.Source, 64, "")),
                        JsonEscape(th.Classification), JsonEscape(th.ClassColor),
                        JsonEscape(CleanText(th.Verdict, 240, "")),
                        numOrNull(th.CpuMin), numOrNull(th.CpuMax),
                        numOrNull(th.RamMin), numOrNull(th.RamMax),
                        numOrNull(th.VcoreMax), numOrNull(th.VdimmMax));
                    var pts = ThermalMonitor.Downsample(ctx.ThermalSamples, 40);
                    for (int i = 0; i < pts.Count; i++)
                    {
                        if (i > 0) sb.Append(",");
                        var pt = pts[i];
                        sb.AppendFormat(inv, "{{\"s\":{0:0.0},\"c\":{1},\"r\":{2},\"e\":{3}}}",
                            pt.Seconds, numOrNull(pt.CpuTempC), numOrNull(pt.RamTempC), pt.CumulativeErrors);
                    }
                    sb.Append("]},");
                }

                // Step-by-step Technician Decision Tree, Address-Line & XMP checks
                if (diag != null && diag.DecisionTreeSteps != null && diag.DecisionTreeSteps.Count > 0)
                {
                    sb.Append("\"decision_tree\":[");
                    for (int i = 0; i < Math.Min(8, diag.DecisionTreeSteps.Count); i++)
                    {
                        if (i > 0) sb.Append(",");
                        sb.AppendFormat("\"{0}\"", JsonEscape(CleanText(diag.DecisionTreeSteps[i], 240, "")));
                    }
                    sb.Append("],");
                }
                if (diag != null && diag.AddressLineCheck != null && diag.AddressLineCheck.Applicable)
                {
                    sb.AppendFormat(inv, "\"addr_fault\":{{\"suspect\":{0},\"bit\":{1},\"pairs\":{2},\"summary\":\"{3}\"}},",
                        diag.AddressLineCheck.IsSuspect ? "true" : "false",
                        diag.AddressLineCheck.SuspectBit,
                        diag.AddressLineCheck.MirrorPairCount,
                        JsonEscape(CleanText(diag.AddressLineCheck.Summary, 240, "")));
                }
                if (diag != null && diag.XmpCheck != null)
                {
                    sb.AppendFormat(inv, "\"xmp_check\":{{\"oc\":{0},\"likely\":{1},\"active\":{2},\"jedec\":{3},\"summary\":\"{4}\"}},",
                        diag.XmpCheck.IsOverclocked ? "true" : "false",
                        diag.XmpCheck.LikelyOcInstability ? "true" : "false",
                        diag.XmpCheck.ActiveSpeedMTs,
                        diag.XmpCheck.JedecBaselineMTs,
                        JsonEscape(CleanText(diag.XmpCheck.Summary, 240, "")));
                }
                if (ctx.BsodReport != null)
                {
                    var bs = ctx.BsodReport;
                    sb.AppendFormat(inv, "\"bsod\":{{\"total\":{0},\"ram_likely\":{1},\"summary\":\"{2}\",\"items\":[",
                        bs.Entries != null ? bs.Entries.Count : 0, bs.RamRelatedCount,
                        JsonEscape(CleanText(bs.Summary, 220, "")));
                    if (bs.Entries != null)
                    {
                        for (int i = 0; i < Math.Min(10, bs.Entries.Count); i++)
                        {
                            if (i > 0) sb.Append(",");
                            var be = bs.Entries[i];
                            sb.AppendFormat(inv, "{{\"time\":\"{0:dd/MM HH:mm}\",\"code\":\"{1}\",\"name\":\"{2}\",\"ram\":{3},\"src\":\"{4}\",\"hint\":\"{5}\"}}",
                                be.Time, JsonEscape(be.CodeHex), JsonEscape(CleanText(be.Name, 40, "")),
                                be.IsRamLikely ? "true" : "false",
                                JsonEscape(CleanText(be.Source, 48, "")),
                                JsonEscape(CleanText(be.Hint, 180, "")));
                        }
                    }
                    sb.Append("]},");
                }

                // WHEA messages
                sb.Append("\"whea_messages\":[");
                if (ctx.Whea != null && ctx.Whea.RecentMessages != null)
                {
                    for (int i = 0; i < Math.Min(10, ctx.Whea.RecentMessages.Count); i++)
                    {
                        if (i > 0) sb.Append(",");
                        sb.AppendFormat("\"{0}\"", JsonEscape(CleanText(ctx.Whea.RecentMessages[i], 200, "")));
                    }
                }
                sb.Append("],");

                // Sticks (with Serial, FormFactor, Onboard, Ranks, RatedSpeed, Voltage)
                sb.Append("\"sticks\":[");
                if (ctx.Sticks != null)
                {
                    for (int i = 0; i < ctx.Sticks.Count; i++)
                    {
                        if (i > 0) sb.Append(",");
                        var s = ctx.Sticks[i];
                        sb.AppendFormat(inv, "{{\"slot\":\"{0}\",\"bank\":\"{1}\",\"mb\":{2},\"type\":\"{3}\",\"speed\":{4},\"mfg\":\"{5}\",\"part\":\"{6}\",\"sn\":\"{7}\",\"ff\":\"{8}\",\"onboard\":{9},\"ranks\":{10},\"volt_mv\":{11},\"dw\":{12},\"tw\":{13},\"ecc\":{14}}}",
                            JsonEscape(s.DeviceLocator), JsonEscape(s.BankLocator ?? ""), s.CapacityMB, JsonEscape(s.MemoryType), s.SpeedMHz,
                            JsonEscape(s.Manufacturer), JsonEscape(s.PartNumber), JsonEscape(s.SerialNumber ?? ""),
                            JsonEscape(s.FormFactor ?? "DIMM"), s.IsSolderedOnboard ? "true" : "false",
                            s.RankCount, s.ConfiguredVoltageMv, s.DataWidth, s.TotalWidth, s.HasEcc ? "true" : "false");
                    }
                }
                sb.Append("],");

                if (ctx.GpuStress != null)
                {
                    sb.AppendFormat(inv, "\"gpu_stress\":{{\"backend\":\"{0}\",\"gpu\":\"{1}\",\"gbps\":{2:0.00},\"err\":{3}}},",
                        JsonEscape(CleanText(ctx.GpuStress.BackendUsed, 48, "")),
                        JsonEscape(CleanText(ctx.GpuStress.GpuName, 64, "")),
                        ctx.GpuStress.ThroughputGBps,
                        ctx.GpuStress.ErrorsFound);
                }
                if (!string.IsNullOrEmpty(ctx.RepairState) || !string.IsNullOrEmpty(ctx.TechNote))
                {
                    sb.AppendFormat(inv, "\"repair_state\":\"{0}\",\"tech_note\":\"{1}\",",
                        JsonEscape(CleanText(ctx.RepairState, 32, "open")),
                        JsonEscape(CleanText(ctx.TechNote, 240, "")));
                }

                // Bench
                sb.AppendFormat(inv, "\"bench\":{{\"write\":{0:0.00},\"read\":{1:0.00},\"copy\":{2:0.00},\"theory\":{3:0.0}}},",
                    ctx.Benchmark != null ? ctx.Benchmark.WriteGBps : 0,
                    ctx.Benchmark != null ? ctx.Benchmark.ReadGBps : 0,
                    ctx.Benchmark != null ? ctx.Benchmark.CopyGBps : 0,
                    ctx.Benchmark != null ? ctx.Benchmark.TheoreticalGBps : 0);

                // Latency
                sb.Append("\"latency\":[");
                if (ctx.Latency != null)
                {
                    for (int i = 0; i < ctx.Latency.Count; i++)
                    {
                        if (i > 0) sb.Append(",");
                        sb.AppendFormat(inv, "{{\"label\":\"{0}\",\"ns\":{1:0.00},\"tier\":\"{2}\"}}",
                            JsonEscape(ctx.Latency[i].Label), ctx.Latency[i].LatencyNs, JsonEscape(ctx.Latency[i].TierHint));
                    }
                }
                sb.Append("],");

                // Patterns (latest 64)
                sb.Append("\"patterns\":[");
                if (ctx.Patterns != null)
                {
                    int startIdx = Math.Max(0, ctx.Patterns.Count - 64);
                    for (int i = startIdx; i < ctx.Patterns.Count; i++)
                    {
                        if (i > startIdx) sb.Append(",");
                        var p = ctx.Patterns[i];
                        sb.AppendFormat(inv, "{{\"pass\":{0},\"name\":\"{1}\",\"sec\":{2:0.00},\"err\":{3}}}",
                            p.PassNumber, JsonEscape(p.PatternName), p.DurationSeconds, p.ErrorsFound);
                    }
                }
                sb.Append("],");

                // Detailed errors (top 100 including XOR mask)
                sb.Append("\"errors\":[");
                if (ctx.Errors != null)
                {
                    int maxErr = Math.Min(100, ctx.Errors.Count);
                    for (int i = 0; i < maxErr; i++)
                    {
                        if (i > 0) sb.Append(",");
                        var e = ctx.Errors[i];
                        sb.AppendFormat(inv, "{{\"t\":\"{0:HH:mm:ss}\",\"pat\":\"{1}\",\"va\":\"0x{2:X16}\",\"pa\":\"{3}\",\"exp\":\"0x{4:X16}\",\"act\":\"0x{5:X16}\",\"xor\":\"0x{6:X16}\",\"flip\":\"{7}\",\"bits\":\"{8}\",\"lane\":\"{9}\"}}",
                            e.Timestamp, JsonEscape(e.PatternName), e.VirtualAddress,
                            e.HasPhysicalAddress ? ("0x" + e.PhysicalAddress.ToString("X12")) : "N/A",
                            e.Expected, e.Actual, e.XorMask, JsonEscape(e.FlipDirection), JsonEscape(e.FaultyBitsText), JsonEscape(e.FaultyLanesText));
                    }
                }
                sb.Append("]}");

                string payload = sb.ToString();
                string st, resp;
                bool ok = PostRawJson(ReportsUrl, payload, out st, out resp);
                if (!ok)
                {
                    if (queueIfOffline && !st.Contains("HTTP 400"))
                        EnqueueLine(ReportQueuePath, payload, 262144);
                    return new ShareReportResult { Success = false, Error = "Chưa gửi được (" + st + ")" };
                }

                var mCode = Regex.Match(resp, "\"code\"\\s*:\\s*\"([^\"]+)\"");
                var mUrl = Regex.Match(resp, "\"url\"\\s*:\\s*\"([^\"]+)\"");
                var mTok = Regex.Match(resp, "\"edit_token\"\\s*:\\s*\"([^\"]+)\"");
                return new ShareReportResult
                {
                    Success = mCode.Success && mUrl.Success,
                    Code = mCode.Success ? mCode.Groups[1].Value : "",
                    Url = mUrl.Success ? mUrl.Groups[1].Value : "",
                    EditToken = mTok.Success ? mTok.Groups[1].Value : "",
                    Error = mCode.Success ? null : "Phản hồi không hợp lệ"
                };
            });
        }

        public static async Task<List<SerialHistoryMatch>> QuerySerialHistoryAsync(IEnumerable<string> serials)
        {
            var list = new List<SerialHistoryMatch>();
            if (Environment.GetEnvironmentVariable("RAMTESTPRO_NO_TELEMETRY") == "1" || serials == null) return list;
            var clean = new List<string>();
            foreach (var raw in serials)
            {
                string s = CleanText(raw, 48, "");
                if (s.Length >= 4 && !clean.Contains(s)) clean.Add(s);
            }
            if (clean.Count == 0) return list;

            return await Task.Run(() =>
            {
                try
                {
                    string qUrl = BaseUrl + "/api/serial?sn=" + Uri.EscapeDataString(string.Join(",", clean));
                    var req = (HttpWebRequest)WebRequest.Create(qUrl);
                    req.UserAgent = "RamTestPro/" + AppVersion;
                    req.Timeout = 6000;
                    string body;
                    using (var resp = (HttpWebResponse)req.GetResponse())
                    using (var sr = new StreamReader(resp.GetResponseStream()))
                        body = sr.ReadToEnd();

                    var mRows = Regex.Matches(body, "\\{\"sn\":\"([^\"]*)\",\"share_code\":\"([^\"]*)\",\"part\":\"([^\"]*)\",\"mfg\":\"([^\"]*)\",\"model\":\"([^\"]*)\",\"total_errors\":(\\d+),\"bad_chips\":\"([^\"]*)\",\"created_at\":(\\d+)");
                    foreach (Match m in mRows)
                    {
                        long errs, ts;
                        long.TryParse(m.Groups[6].Value, out errs);
                        long.TryParse(m.Groups[8].Value, out ts);
                        list.Add(new SerialHistoryMatch
                        {
                            Serial = m.Groups[1].Value,
                            ShareCode = m.Groups[2].Value,
                            Part = m.Groups[3].Value,
                            Mfg = m.Groups[4].Value,
                            Model = m.Groups[5].Value,
                            TotalErrors = errs,
                            BadChips = m.Groups[7].Value,
                            CreatedAt = ts
                        });
                    }
                }
                catch { }
                return list;
            });
        }

        public static async Task<bool> UpdateReportMetaAsync(string shareCode, string editToken, string repairState, string techNote)
        {
            if (string.IsNullOrEmpty(shareCode) || string.IsNullOrEmpty(editToken)) return false;
            return await Task.Run(() =>
            {
                string json = string.Format("{{\"share_code\":\"{0}\",\"edit_token\":\"{1}\",\"repair_state\":\"{2}\",\"tech_note\":\"{3}\"}}",
                    JsonEscape(shareCode), JsonEscape(editToken),
                    JsonEscape(CleanText(repairState, 32, "open")),
                    JsonEscape(CleanText(techNote, 240, "")));
                string st, body;
                return PostRawJson(BaseUrl + "/api/report-meta", json, out st, out body);
            });
        }
    }
}







































