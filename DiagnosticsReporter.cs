using System;
using System.Collections.Generic;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace RamTestPro
{
    /// <summary>
    /// Sends crash, engine error, and RAM/WHEA fault reports to the dedicated Cloudflare Worker
    /// (https://ramtestpro-reports.bangachieu2.workers.dev/v1/events).
    /// Disable with RAMTESTPRO_NO_TELEMETRY=1.
    /// </summary>
    public static class DiagnosticsReporter
    {
        public const string CollectorUrl = "https://ramtestpro-reports.bangachieu2.workers.dev/v1/events";
        public const string DashboardUrl = "https://ramtestpro-reports.bangachieu2.workers.dev/";
        public const string AppVersion = "1.0.2";

        private static int _osBuild = 0;
        private static string _model;
        private static string _board;
        private static string _cpu;
        private static string _ram;
        private static bool _specsLoaded;

        static DiagnosticsReporter()
        {
            try { ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072; } catch { } // TLS 1.2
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

        public static bool SendSync(
            string code,
            string detail,
            int lineNumber,
            out string statusMessage,
            string chipLanes = "",
            long ramErrors = 0,
            int wheaErrors = 0,
            int healthScore = 100,
            bool aweActive = false)
        {
            statusMessage = "";
            if (Environment.GetEnvironmentVariable("RAMTESTPRO_NO_TELEMETRY") == "1")
            {
                statusMessage = "Telemetry disabled";
                return false;
            }

            try
            {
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

                var req = (HttpWebRequest)WebRequest.Create(CollectorUrl);
                req.Method = "POST";
                req.ContentType = "application/json";
                req.UserAgent = "RamTestPro/" + AppVersion;
                req.Timeout = 8000;
                req.ReadWriteTimeout = 8000;

                byte[] bytes = Encoding.UTF8.GetBytes(payload);
                req.ContentLength = bytes.Length;
                using (var stream = req.GetRequestStream())
                    stream.Write(bytes, 0, bytes.Length);

                using (var resp = (HttpWebResponse)req.GetResponse())
                {
                    int status = (int)resp.StatusCode;
                    statusMessage = "HTTP " + status;
                    return status == 204 || status == 200;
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
    }
}

