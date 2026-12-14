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

    public class InterruptedSessionRecovery
    {
        public bool HasRecovery;
        public string SummaryMessage = "";
        public string CaseId = "";
        public ulong TestedMB;
        public int LastPass = 1;
        public string LastPattern = "";
        public List<RamErrorRecord> Errors = new List<RamErrorRecord>();
        public List<ulong> FaultyPfns = new List<ulong>();
    }

    /// <summary>
    /// Black-box BSOD Flight Recorder + Instant Fault Checkpoint (WriteThrough) + History Manager.
    /// Automatically uses portable folder beside .exe in WinPE environments.
    /// </summary>
    public static class FlightRecorder
    {
        private static readonly object _checkpointLock = new object();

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
        private static string FaultCheckpointPath { get { return Path.Combine(DataDir, "flightbox_faults.tsv"); } }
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

        public static void SaveInstantFaultCheckpoint(
            string caseId,
            ulong testedMB,
            int pass,
            string pattern,
            long totalErrors,
            IReadOnlyList<RamErrorRecord> errors,
            IEnumerable<ulong> pfns)
        {
            lock (_checkpointLock)
            {
                try
                {
                    var sb = new StringBuilder();
                    sb.AppendFormat(System.Globalization.CultureInfo.InvariantCulture,
                        "META\t{0}\t{1}\t{2}\t{3}\t{4}\r\n",
                        (caseId ?? "").Replace("\t", " "), testedMB, pass, (pattern ?? "").Replace("\t", " "), totalErrors);

                    if (pfns != null)
                    {
                        var pfnHex = new List<string>();
                        foreach (ulong p in pfns)
                        {
                            if (pfnHex.Count >= 256) break;
                            pfnHex.Add("0x" + p.ToString("X"));
                        }
                        if (pfnHex.Count > 0) sb.AppendLine("PFNS\t" + string.Join(",", pfnHex));
                    }

                    if (errors != null)
                    {
                        int n = Math.Min(32, errors.Count);
                        for (int i = 0; i < n; i++)
                        {
                            var e = errors[i];
                            if (e == null) continue;
                            sb.AppendFormat(System.Globalization.CultureInfo.InvariantCulture,
                                "ERR\t{0:o}\t{1}\t0x{2:X}\t0x{3:X}\t{4}\t0x{5:X}\t0x{6:X}\r\n",
                                e.Timestamp, (e.PatternName ?? "").Replace("\t", " "),
                                e.VirtualAddress, e.PhysicalAddress, e.HasPhysicalAddress ? 1 : 0, e.Expected, e.Actual);
                        }
                    }

                    byte[] bytes = Encoding.UTF8.GetBytes(sb.ToString());
                    using (var fs = new FileStream(FaultCheckpointPath, FileMode.Create, FileAccess.Write, FileShare.Read, 4096, FileOptions.WriteThrough))
                    {
                        fs.Write(bytes, 0, bytes.Length);
                        fs.Flush(true);
                    }
                }
                catch { }
            }
        }

        public static void MarkCleanExit()
        {
            try
            {
                if (File.Exists(FlightPath)) File.Delete(FlightPath);
                if (File.Exists(FaultCheckpointPath)) File.Delete(FaultCheckpointPath);
            }
            catch { }
        }

        public static InterruptedSessionRecovery RecoverInterruptedSession()
        {
            var rec = new InterruptedSessionRecovery();
            try
            {
                bool hasFlight = File.Exists(FlightPath);
                bool hasFaults = File.Exists(FaultCheckpointPath);
                if (!hasFlight && !hasFaults) return rec;

                string txt = hasFlight ? File.ReadAllText(FlightPath, Encoding.UTF8) : "";
                if (hasFlight) File.Delete(FlightPath);
                if (hasFlight && !txt.Contains("CLEAN=0") && !hasFaults) return rec;

                rec.HasRecovery = true;
                rec.CaseId = Extract(txt, "CASE");
                ulong.TryParse(Extract(txt, "MB"), out rec.TestedMB);
                int.TryParse(Extract(txt, "PASS"), out rec.LastPass);
                rec.LastPattern = Extract(txt, "PATTERN");

                if (hasFaults)
                {
                    try
                    {
                        var lines = File.ReadAllLines(FaultCheckpointPath, Encoding.UTF8);
                        File.Delete(FaultCheckpointPath);
                        foreach (string ln in lines)
                        {
                            if (string.IsNullOrWhiteSpace(ln)) continue;
                            string[] cols = ln.Split('\t');
                            if (cols[0] == "META" && cols.Length >= 5)
                            {
                                if (string.IsNullOrEmpty(rec.CaseId)) rec.CaseId = cols[1];
                                ulong mb2; if (rec.TestedMB == 0 && ulong.TryParse(cols[2], out mb2)) rec.TestedMB = mb2;
                                int p2; if (rec.LastPass == 0 && int.TryParse(cols[3], out p2)) rec.LastPass = p2;
                                if (string.IsNullOrEmpty(rec.LastPattern)) rec.LastPattern = cols[4];
                            }
                            else if (cols[0] == "PFNS" && cols.Length >= 2)
                            {
                                foreach (string hx in cols[1].Split(','))
                                {
                                    string t = hx.Trim().Replace("0x", "");
                                    ulong pfnAddr;
                                    if (ulong.TryParse(t, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out pfnAddr))
                                        rec.FaultyPfns.Add(pfnAddr);
                                }
                            }
                            else if (cols[0] == "ERR" && cols.Length >= 8)
                            {
                                DateTime ts;
                                if (!DateTime.TryParse(cols[1], System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out ts))
                                    ts = DateTime.Now;
                                ulong va = 0, pa = 0, exp = 0, act = 0;
                                ulong.TryParse(cols[3].Replace("0x", ""), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out va);
                                ulong.TryParse(cols[4].Replace("0x", ""), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out pa);
                                bool hasP = cols[5] == "1";
                                ulong.TryParse(cols[6].Replace("0x", ""), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out exp);
                                ulong.TryParse(cols[7].Replace("0x", ""), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out act);
                                rec.Errors.Add(new RamErrorRecord
                                {
                                    Timestamp = ts,
                                    PatternName = cols[2] + " [Phục hồi BSOD]",
                                    VirtualAddress = va,
                                    PhysicalAddress = pa,
                                    HasPhysicalAddress = hasP,
                                    Expected = exp,
                                    Actual = act
                                });
                            }
                        }
                    }
                    catch { }
                }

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
                                    bugCheck = " • Kernel-Power 41 (Sập nguồn/Treo cứng)";
                            }
                        }
                    }
                    catch { }
                }

                rec.SummaryMessage = string.Format(
                    "Phát hiện lần test trước dừng đột ngột (BSOD/Treo cứng) tại bài '{0}', vòng {1} ({2} MB){3}.{4}",
                    rec.LastPattern, rec.LastPass, rec.TestedMB, bugCheck,
                    rec.Errors.Count > 0 ? string.Format("\n✓ Đã khôi phục {0} mẫu lỗi & {1} trang PFN từ Hộp đen tức thời!", rec.Errors.Count, rec.FaultyPfns.Count) : "");
                DiagnosticsReporter.ReportAsync("bsod_recovery", rec.SummaryMessage);
            }
            catch { }
            return rec;
        }

        /// <summary>
        /// Checks if previous run ended unexpectedly (BSOD / hard reboot) and reads Windows EventLog BugCheck / Kernel-Power.
        /// </summary>
        public static string CheckPreviousCrashOrBsod()
        {
            var r = RecoverInterruptedSession();
            return r.HasRecovery ? r.SummaryMessage : null;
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
