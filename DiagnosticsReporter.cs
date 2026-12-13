using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace RamTestPro
{
    /// <summary>
    /// Sends crash & error telemetry to truongphatdpi-reports.bangachieu2.workers.dev/v1/events
    /// conforming strictly to the worker's `telemDetail` validation contract (HTTP 204).
    /// </summary>
    public static class DiagnosticsReporter
    {
        public const string CollectorUrl = "https://truongphatdpi-reports.bangachieu2.workers.dev/v1/events";
        public const string AppVersion = "1.0.1";

        private static int _osBuild = -1;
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

            _osBuild = 0;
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
                ? string.Format("{0:0}GB {1} {2}", Math.Round(mem.TotalGB), ramType, speed)
                : string.Format("{0:0}GB {1}", Math.Round(mem.TotalGB), ramType);

            _model = SanitizeModel(string.IsNullOrWhiteSpace(sysProd) ? "RamTestPro PC" : "RamTestPro " + sysProd);
            _board = SanitizeSpec(string.IsNullOrWhiteSpace(boardProd) ? "RamTestPro" : boardProd, 64, "RamTestPro");
            _cpu = SanitizeSpec(machine.CpuName, 64, "Unknown CPU");
            _ram = SanitizeSpec(ramRaw, 24, "Unknown RAM");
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

        // Model regex on worker: ^[a-zA-Z0-9 ._()-]{1,48}$ and no 8 consecutive digits
        private static string SanitizeModel(string raw)
        {
            string s = Regex.Replace(raw ?? "", @"[^a-zA-Z0-9 ._()-]", " ");
            s = Regex.Replace(s, @"\d{8,}", "");
            s = Regex.Replace(s, @"\s+", " ").Trim();
            if (s.Length > 48) s = s.Substring(0, 48).Trim();
            return string.IsNullOrEmpty(s) ? "RamTestPro PC" : s;
        }

        // Spec regex on worker: ^[a-zA-Z0-9 ._()+/-]{1,max}$ and no 8 consecutive digits
        private static string SanitizeSpec(string raw, int maxLen, string fallback)
        {
            string s = Regex.Replace(raw ?? "", @"[^a-zA-Z0-9 ._()+/-]", " ");
            s = Regex.Replace(s, @"\d{8,}", "");
            s = Regex.Replace(s, @"\s+", " ").Trim();
            if (s.Length > maxLen) s = s.Substring(0, maxLen).Trim();
            return string.IsNullOrEmpty(s) ? fallback : s;
        }

        private static string SanitizeDetail(string raw)
        {
            string s = Regex.Replace(raw ?? "", @"[\x00-\x08\x0b\x0c\x0e-\x1f\r\n]+", " ").Trim();
            if (s.Length > 235) s = s.Substring(0, 235);
            return s;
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

        /// <summary>
        /// Valid codes accepted by worker: panic, startup, admin, engine_start, engine_exit,
        /// update_check, update_download, update_apply, test.
        /// </summary>
        public static bool SendSync(string code, string detail, int lineNumber, out string statusMessage)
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
                int safeLine = (code == "panic" && lineNumber > 0 && lineNumber <= 10000000) ? lineNumber : 0;
                long unixNow = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
                string taggedDetail = SanitizeDetail("[RamTestPro] " + (detail ?? ""));

                string payload = string.Format(
                    "{{\"at\":{0},\"board\":\"{1}\",\"build\":{2},\"code\":\"{3}\",\"cpu\":\"{4}\",\"cpu_temp\":-1,\"detail\":\"{5}\",\"ec_fw\":\"\",\"fan_mode\":\"ramtest\",\"fan_rpm\":-1,\"gpu\":\"N/A\",\"gpu_temp\":-1,\"id\":\"{6}\",\"line\":{7},\"model\":\"{8}\",\"ram\":\"{9}\",\"ssd\":\"\",\"version\":\"{10}\"}}",
                    unixNow,
                    JsonEscape(_board),
                    _osBuild,
                    JsonEscape(code),
                    JsonEscape(_cpu),
                    JsonEscape(taggedDetail),
                    RandomHex32(),
                    safeLine,
                    JsonEscape(_model),
                    JsonEscape(_ram),
                    AppVersion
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
    }
}




