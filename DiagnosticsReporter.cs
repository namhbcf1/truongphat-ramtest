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
        public string Error;
    }

    /// <summary>
    /// Dedicated Cloudflare Worker client (https://ramtestpro-reports.bangachieu2.workers.dev)
    /// with Offline Event Queue + Online Shareable Report (/r/TP-XXXXXX).
    /// Disable telemetry with RAMTESTPRO_NO_TELEMETRY=1.
    /// </summary>
    public static class DiagnosticsReporter
    {
        public const string BaseUrl = "https://ramtestpro-reports.bangachieu2.workers.dev";
        public const string CollectorUrl = BaseUrl + "/v1/events";
        public const string ReportsUrl = BaseUrl + "/v1/reports";
        public const string DashboardUrl = BaseUrl + "/";
        public const string AppVersion = "1.1.0";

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

        private static string QueueFilePath
        {
            get
            {
                string dir = HardwareInfo.DetectWinPe()
                    ? AppDomain.CurrentDomain.BaseDirectory
                    : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RamTestPro");
                try { Directory.CreateDirectory(dir); } catch { }
                return Path.Combine(dir, "pending_events.jsonl");
            }
        }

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
            return s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\t", " ");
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
                req.Timeout = 8000;
                req.ReadWriteTimeout = 8000;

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

        private static void EnqueueOffline(string payload)
        {
            lock (_queueLock)
            {
                try
                {
                    string path = QueueFilePath;
                    if (File.Exists(path) && new FileInfo(path).Length > 65536) return;
                    File.AppendAllText(path, payload + "\n", Encoding.UTF8);
                }
                catch { }
            }
        }

        public static void FlushOfflineQueueAsync()
        {
            if (Environment.GetEnvironmentVariable("RAMTESTPRO_NO_TELEMETRY") == "1") return;
            Task.Run(() =>
            {
                lock (_queueLock)
                {
                    try
                    {
                        string path = QueueFilePath;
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
                            if (!PostRawJson(CollectorUrl, trimmed, out st, out body))
                            {
                                // Drop 400 bad payloads, keep network failures for retry
                                if (!st.Contains("HTTP 400")) { remaining.Add(trimmed); stop = true; }
                            }
                        }
                        if (remaining.Count == 0) File.Delete(path);
                        else File.WriteAllLines(path, remaining, Encoding.UTF8);
                    }
                    catch { }
                }
            });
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
                EnqueueOffline(payload);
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

        public static async Task<ShareReportResult> UploadShareReportAsync(
            string caseId,
            SystemMachineInfo machine,
            MemoryStatusInfo mem,
            List<RamStickInfo> sticks,
            FaultDiagnosis diag,
            WheaErrorSummary whea,
            IReadOnlyList<PatternRunResult> patterns,
            BenchmarkResult bench,
            List<LatencyPoint> latency,
            ulong testedMB,
            double coveragePct)
        {
            return await Task.Run(() =>
            {
                EnsureSpecs();
                var inv = CultureInfo.InvariantCulture;
                var sb = new StringBuilder();
                sb.Append("{");
                sb.AppendFormat(inv, "\"case_id\":\"{0}\",", JsonEscape(CleanText(caseId, 64, "")));
                sb.AppendFormat(inv, "\"version\":\"{0}\",", AppVersion);
                sb.AppendFormat(inv, "\"model\":\"{0}\",", JsonEscape(_model));
                sb.AppendFormat(inv, "\"cpu\":\"{0}\",", JsonEscape(_cpu));
                sb.AppendFormat(inv, "\"os\":\"{0}\",", JsonEscape(CleanText(machine != null ? machine.OsVersion : "", 64, "Windows")));
                sb.AppendFormat(inv, "\"total_gb\":{0:0.##},", mem != null ? mem.TotalGB : 0);
                sb.AppendFormat(inv, "\"tested_mb\":{0},", testedMB);
                sb.AppendFormat(inv, "\"coverage_pct\":{0:0.0},", coveragePct);
                sb.AppendFormat(inv, "\"health_score\":{0},", diag != null ? diag.HealthScore : 100);
                sb.AppendFormat(inv, "\"total_errors\":{0},", diag != null ? diag.TotalErrors : 0);
                sb.AppendFormat(inv, "\"whea_errors\":{0},", whea != null ? whea.TotalEvents : 0);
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

                // Sticks
                sb.Append("\"sticks\":[");
                if (sticks != null)
                {
                    for (int i = 0; i < sticks.Count; i++)
                    {
                        if (i > 0) sb.Append(",");
                        var s = sticks[i];
                        sb.AppendFormat(inv, "{{\"slot\":\"{0}\",\"mb\":{1},\"type\":\"{2}\",\"speed\":{3},\"mfg\":\"{4}\",\"part\":\"{5}\"}}",
                            JsonEscape(s.DeviceLocator), s.CapacityMB, JsonEscape(s.MemoryType), s.SpeedMHz,
                            JsonEscape(s.Manufacturer), JsonEscape(s.PartNumber));
                    }
                }
                sb.Append("],");

                // Bench
                sb.AppendFormat(inv, "\"bench\":{{\"write\":{0:0.00},\"read\":{1:0.00},\"copy\":{2:0.00}}},",
                    bench != null ? bench.WriteGBps : 0, bench != null ? bench.ReadGBps : 0, bench != null ? bench.CopyGBps : 0);

                // Latency
                sb.Append("\"latency\":[");
                if (latency != null)
                {
                    for (int i = 0; i < latency.Count; i++)
                    {
                        if (i > 0) sb.Append(",");
                        sb.AppendFormat(inv, "{{\"label\":\"{0}\",\"ns\":{1:0.00},\"tier\":\"{2}\"}}",
                            JsonEscape(latency[i].Label), latency[i].LatencyNs, JsonEscape(latency[i].TierHint));
                    }
                }
                sb.Append("],");

                // Patterns (latest 24)
                sb.Append("\"patterns\":[");
                if (patterns != null)
                {
                    int startIdx = Math.Max(0, patterns.Count - 24);
                    for (int i = startIdx; i < patterns.Count; i++)
                    {
                        if (i > startIdx) sb.Append(",");
                        var p = patterns[i];
                        sb.AppendFormat(inv, "{{\"pass\":{0},\"name\":\"{1}\",\"sec\":{2:0.00},\"err\":{3}}}",
                            p.PassNumber, JsonEscape(p.PatternName), p.DurationSeconds, p.ErrorsFound);
                    }
                }
                sb.Append("]}");

                string st, resp;
                bool ok = PostRawJson(ReportsUrl, sb.ToString(), out st, out resp);
                if (!ok) return new ShareReportResult { Success = false, Error = "Không gửi được báo cáo (" + st + ")" };

                var mCode = Regex.Match(resp, "\"code\"\\s*:\\s*\"([^\"]+)\"");
                var mUrl = Regex.Match(resp, "\"url\"\\s*:\\s*\"([^\"]+)\"");
                return new ShareReportResult
                {
                    Success = mCode.Success && mUrl.Success,
                    Code = mCode.Success ? mCode.Groups[1].Value : "",
                    Url = mUrl.Success ? mUrl.Groups[1].Value : "",
                    Error = mCode.Success ? null : "Phản hồi không hợp lệ"
                };
            });
        }
    }
}



