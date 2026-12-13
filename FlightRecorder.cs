using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace RamTestPro
{
    public class TestHistoryEntry
    {
        public string Timestamp;
        public string CaseId;
        public ulong TestedMB;
        public double CoveragePct;
        public long TotalErrors;
        public int WheaErrors;
        public int HealthScore;
        public string Lanes;
    }

    /// <summary>
    /// Black-box BSOD Flight Recorder + Before/After Test History Manager.
    /// Automatically uses portable folder beside .exe in WinPE environments.
    /// </summary>
    public static class FlightRecorder
    {
        private static string DataDir
        {
            get
            {
                if (HardwareInfo.DetectWinPe())
                    return AppDomain.CurrentDomain.BaseDirectory;
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RamTestPro");
                Directory.CreateDirectory(dir);
                return dir;
            }
        }

        private static string FlightPath { get { return Path.Combine(DataDir, "flightbox.txt"); } }
        private static string HistoryPath { get { return Path.Combine(DataDir, "history.tsv"); } }

        public static void MarkRunStart(string caseId, ulong testedMB, int pass, string pattern)
        {
            try
            {
                string content = string.Format("CLEAN=0\nSTART={0:o}\nCASE={1}\nMB={2}\nPASS={3}\nPATTERN={4}\n",
                    DateTime.Now, caseId ?? "", testedMB, pass, pattern ?? "");
                File.WriteAllText(FlightPath, content, Encoding.UTF8);
            }
            catch { }
        }

        public static void UpdateRunState(string caseId, ulong testedMB, int pass, string pattern, long errors)
        {
            try
            {
                string content = string.Format("CLEAN=0\nSTART={0:o}\nCASE={1}\nMB={2}\nPASS={3}\nPATTERN={4}\nERRORS={5}\n",
                    DateTime.Now, caseId ?? "", testedMB, pass, pattern ?? "", errors);
                File.WriteAllText(FlightPath, content, Encoding.UTF8);
            }
            catch { }
        }

        public static void MarkCleanExit()
        {
            try
            {
                if (File.Exists(FlightPath)) File.Delete(FlightPath);
            }
            catch { }
        }

        /// <summary>
        /// Checks if previous run ended unexpectedly (BSOD / hard reboot) and reads Windows EventLog BugCheck / Kernel-Power.
        /// </summary>
        public static string CheckPreviousCrashOrBsod()
        {
            try
            {
                if (!File.Exists(FlightPath)) return null;
                string txt = File.ReadAllText(FlightPath, Encoding.UTF8);
                File.Delete(FlightPath);
                if (!txt.Contains("CLEAN=0")) return null;

                string pat = Extract(txt, "PATTERN");
                string pass = Extract(txt, "PASS");
                string mb = Extract(txt, "MB");
                string bugCheck = "";

                if (!HardwareInfo.DetectWinPe())
                {
                    try
                    {
                        using (var log = new EventLog("System"))
                        {
                            DateTime cutoff = DateTime.Now.AddHours(-6);
                            for (int i = log.Entries.Count - 1; i >= 0; i--)
                            {
                                var e = log.Entries[i];
                                if (e.TimeGenerated < cutoff) break;
                                long eid = e.InstanceId & 0xFFFF;
                                if (eid == 1001 && (e.Source.IndexOf("WER", StringComparison.OrdinalIgnoreCase) >= 0 || e.Source.IndexOf("BugCheck", StringComparison.OrdinalIgnoreCase) >= 0))
                                {
                                    var m = Regex.Match(e.Message ?? "", @"0x[0-9a-fA-F]{4,8}");
                                    bugCheck = " • BugCheck " + (m.Success ? m.Value : "ID 1001");
                                    break;
                                }
                                if (eid == 41 && e.Source.IndexOf("Kernel-Power", StringComparison.OrdinalIgnoreCase) >= 0)
                                {
                                    bugCheck = " • Kernel-Power 41 (Sập nguồn/BSOD)";
                                }
                            }
                        }
                    }
                    catch { }
                }

                string msg = string.Format("Phát hiện lần test trước dừng đột ngột (nghi BSOD/Reset) tại bài '{0}', vòng {1} ({2} MB){3}.", pat, pass, mb, bugCheck);
                DiagnosticsReporter.ReportAsync("bsod_recovery", msg);
                return msg;
            }
            catch { return null; }
        }

        private static string Extract(string text, string key)
        {
            var m = Regex.Match(text, "^" + key + "=(.*)$", RegexOptions.Multiline);
            return m.Success ? m.Groups[1].Value.Trim() : "";
        }

        public static void AppendHistory(string caseId, ulong testedMB, double coveragePct, FaultDiagnosis diag, WheaErrorSummary whea)
        {
            try
            {
                var lanes = new List<string>();
                for (int i = 0; i < 8; i++) if (diag.LaneErrorCounts[i] > 0) lanes.Add("C" + (i + 1));
                string line = string.Format("{0:dd/MM/yyyy HH:mm}\t{1}\t{2}\t{3:0.0}\t{4}\t{5}\t{6}\t{7}",
                    DateTime.Now, (caseId ?? "").Replace("\t", " "), testedMB, coveragePct,
                    diag.TotalErrors, whea != null ? whea.TotalEvents : 0, diag.HealthScore, string.Join(",", lanes));
                File.AppendAllText(HistoryPath, line + Environment.NewLine, Encoding.UTF8);
            }
            catch { }
        }

        public static TestHistoryEntry GetPreviousHistory()
        {
            try
            {
                if (!File.Exists(HistoryPath)) return null;
                var lines = File.ReadAllLines(HistoryPath, Encoding.UTF8);
                if (lines.Length < 1) return null;
                string last = lines[lines.Length - 1];
                var parts = last.Split('\t');
                if (parts.Length < 8) return null;
                ulong mb; double cov; long err; int whea; int score;
                ulong.TryParse(parts[2], out mb);
                double.TryParse(parts[3], out cov);
                long.TryParse(parts[4], out err);
                int.TryParse(parts[5], out whea);
                int.TryParse(parts[6], out score);
                return new TestHistoryEntry
                {
                    Timestamp = parts[0],
                    CaseId = parts[1],
                    TestedMB = mb,
                    CoveragePct = cov,
                    TotalErrors = err,
                    WheaErrors = whea,
                    HealthScore = score,
                    Lanes = parts[7]
                };
            }
            catch { return null; }
        }
    }
}
