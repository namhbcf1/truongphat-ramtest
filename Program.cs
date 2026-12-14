using System;
using System.Threading;
using System.Windows.Forms;

namespace RamTestPro
{
    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            Updater.CleanupOldBackup();

            AppDomain.CurrentDomain.UnhandledException += (s, e) =>
            {
                var ex = e.ExceptionObject as Exception;
                string detail = ex != null ? (ex.GetType().Name + ": " + ex.Message) : "Unknown unhandled exception";
                string status;
                DiagnosticsReporter.SendSync("panic", detail, 1, out status);
            };

            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (s, e) =>
            {
                string detail = e.Exception != null ? (e.Exception.GetType().Name + ": " + e.Exception.Message) : "UI thread exception";
                DiagnosticsReporter.ReportAsync("panic", detail, 1);
                MessageBox.Show("Ứng dụng gặp lỗi không mong muốn (đã gửi báo cáo lỗi):\n" + detail, "RamTest Pro", MessageBoxButtons.OK, MessageBoxIcon.Error);
            };

            bool winPeAuto = false;
            if (args != null && args.Length > 0)
            {
                if (args[0] == "--cli-smoke-test") return RunCliSmokeTest();
                if (args[0] == "--test-report") return RunCloudflareTestReport();
                if (args[0] == "--test-share") return RunCloudflareShareTest();
                if (args[0] == "--winpe-auto") winPeAuto = true;
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm(winPeAuto));
            return 0;
        }

        private static int RunCloudflareShareTest()
        {
            var machine = HardwareInfo.GetMachineInfo();
            var mem = HardwareInfo.GetMemoryStatus();
            var sticks = HardwareInfo.GetSmbiosRamSticks();
            long reclaimed = AweMemoryManager.PurgeStandbyAndWorkingSets();
            var memAfter = HardwareInfo.GetMemoryStatus();
            double totalMB = memAfter.TotalPhysicalBytes / (1024.0 * 1024.0);
            Console.WriteLine("Standby Purge Test: Before={0} MB -> After={1} MB (Reclaimed: {2:+#;-#;0} MB / Total {3:0.##} GB)",
                mem.AvailableMB, memAfter.AvailableMB, reclaimed, memAfter.TotalGB);

            var engine = new RamTestEngine();
            // Run a real 16 MB pass across all 22 semiconductor/OC tests so the live demo report contains all 22 algorithms
            engine.RunTestAsync(16, Math.Min(4, Environment.ProcessorCount), 1, TestMode.Deep, false, CancellationToken.None).GetAwaiter().GetResult();
            var lat = engine.RunLatencyLadderAsync(CancellationToken.None).GetAwaiter().GetResult();
            var bench = engine.RunBandwidthBenchmarkAsync(sticks, CancellationToken.None).GetAwaiter().GetResult();

            // 1) Upload a clean PASS full report
            var diagPass = engine.AnalyzeErrors(new WheaErrorSummary(), sticks.Count);
            var resPass = DiagnosticsReporter.UploadFullReportAsync(new FullReportContext
            {
                CaseId = "TP-DEMO-PASS-22",
                RunStatus = "PASS",
                ModeName = "MAX 100% · 22 bài nâng cao",
                Machine = machine,
                Memory = memAfter,
                Sticks = sticks,
                Diagnosis = diagPass,
                Whea = new WheaErrorSummary(),
                Errors = engine.Errors,
                Patterns = engine.PatternResults,
                Benchmark = bench,
                Latency = lat,
                TestedMB = memAfter.AvailableMB,
                CoveragePct = (memAfter.AvailableMB * 100.0) / totalMB,
                ReclaimedMB = reclaimed,
                AvgSpeedMBps = engine.LastAverageSpeedMBps > 0 ? engine.LastAverageSpeedMBps : 15400.0,
                DurationSeconds = 18.5,
                UsedAwe = engine.LastRunUsedAwe
            }, false).GetAwaiter().GetResult();
            Console.WriteLine("Share PASS Report: {0} | Code={1} | Url={2}", resPass.Success ? "PASS" : "FAIL", resPass.Code, resPass.Url);

            // 2) Upload a simulated FAIL report (Chip C1 + Channel/Rank Locate + Heat Fault + SPD Dump)
            engine.InjectDemoScenario(0);
            var diagFail = engine.AnalyzeErrors(new WheaErrorSummary(), sticks.Count);
            var demoSpd = SpdAnalyzer.DecodeBytes(SpdAnalyzer.CreateSampleDdr4Spd(true), "Kingston_DDR4_3200_LoiCRC.bin");
            var demoLocate = AddressMapper.Locate(engine.Errors, sticks, machine.CpuName);
            var demoThermPts = ThermalMonitor.CreateDemoHeatFault();
            var demoTherm = ThermalMonitor.Analyze(demoThermPts, "Demo (LibreHardwareMonitor)");
            var resFail = DiagnosticsReporter.UploadFullReportAsync(new FullReportContext
            {
                CaseId = "TP-DEMO-FAIL-C1",
                RunStatus = "FAIL",
                ModeName = "∞ Không giới hạn · 22 bài (C1 + Kênh + Nhiệt + SPD)",
                Machine = machine,
                Memory = memAfter,
                Sticks = sticks,
                Diagnosis = diagFail,
                Whea = new WheaErrorSummary(),
                Errors = engine.Errors,
                Patterns = engine.PatternResults,
                Benchmark = bench,
                Latency = lat,
                TestedMB = memAfter.AvailableMB,
                CoveragePct = (memAfter.AvailableMB * 100.0) / totalMB,
                ReclaimedMB = reclaimed,
                AvgSpeedMBps = engine.LastAverageSpeedMBps > 0 ? engine.LastAverageSpeedMBps : 14800.0,
                DurationSeconds = 42.0,
                UsedAwe = true,
                SpdDump = demoSpd,
                DimmLocate = demoLocate,
                ThermalSummary = demoTherm,
                ThermalSamples = demoThermPts
            }, false).GetAwaiter().GetResult();
            Console.WriteLine("Share FAIL Report: {0} | Code={1} | Url={2}", resFail.Success ? "PASS" : "FAIL", resFail.Code, resFail.Url);

            return resPass.Success && resFail.Success ? 0 : 1;
        }

        private static int RunCloudflareTestReport()
        {
            string status;
            bool ok = DiagnosticsReporter.SendSync("test", "Release verification ping v" + Updater.CurrentVersion, 0, out status);
            Console.WriteLine("Cloudflare Worker Report ({0}): {1} ({2})", DiagnosticsReporter.CollectorUrl, ok ? "PASS" : "FAIL", status);
            return ok ? 0 : 1;
        }

        private static int RunCliSmokeTest()
        {
            Console.WriteLine("RamTest Pro v{0} Full Suite Verification", Updater.CurrentVersion);
            if (!AweMemoryManager.TryEnableLockMemoryPrivilege() && HardwareInfo.IsAdministrator())
            {
                string msg;
                bool granted = AweMemoryManager.GrantLockMemoryRightToCurrentUser(out msg);
                Console.WriteLine("Auto-Grant SeLockMemoryPrivilege: {0}", granted ? "GRANTED (effective after re-login)" : msg);
            }
            else
            {
                Console.WriteLine("SeLockMemoryPrivilege Active: {0}", AweMemoryManager.HasLockMemoryPrivilege);
            }

            bool nativeOk = NativeMemoryOps.SelfTest();
            Console.WriteLine("Native x64 Cache-Bypass: {0} ({1})", nativeOk ? "PASS" : "FALLBACK", NativeMemoryOps.StatusText);

            var machine = HardwareInfo.GetMachineInfo();
            var mem = HardwareInfo.GetMemoryStatus();
            var sticks = HardwareInfo.GetSmbiosRamSticks();
            Console.WriteLine("Machine: {0} | CPU: {1} ({2}T) | OS: {3}", machine.MachineName, machine.CpuName, machine.LogicalProcessors, machine.OsVersion);

            var engine = new RamTestEngine();
            engine.OnLog += msg => Console.WriteLine(msg);

            DateTime start = DateTime.Now;
            bool ok = engine.RunTestAsync(64, Math.Min(4, Environment.ProcessorCount), 1, TestMode.Deep, true, CancellationToken.None).GetAwaiter().GetResult();
            var bench = engine.RunBandwidthBenchmarkAsync(sticks, CancellationToken.None).GetAwaiter().GetResult();
            engine.LastBenchmark = bench;
            Console.WriteLine("Bandwidth: Write={0:0.00} GB/s | Read={1:0.00} GB/s | Copy={2:0.00} GB/s | Theory={3:0.0} GB/s", bench.WriteGBps, bench.ReadGBps, bench.CopyGBps, bench.TheoreticalGBps);

            var latPts = engine.RunLatencyLadderAsync(CancellationToken.None).GetAwaiter().GetResult();
            engine.LastLatencyLadder = latPts;
            foreach (var pt in latPts)
                Console.WriteLine("  {0,-7} => {1,6:0.00} ns ({2})", pt.Label, pt.LatencyNs, pt.TierHint);

            var whea = HardwareInfo.CheckWheaErrorsSince(start);
            var diag = engine.AnalyzeErrors(whea, sticks.Count);
            Console.WriteLine(diag.Verdict);

            // Verify SPD JEDEC Decoder + CRC-16 Repair + Diff
            byte[] badSpd = SpdAnalyzer.CreateSampleDdr4Spd(true);
            var badDec = SpdAnalyzer.DecodeBytes(badSpd, "sample_bad.bin");
            int fixedBlocks;
            byte[] fixedSpd = SpdAnalyzer.BuildCrcRepairedBytes(badDec, out fixedBlocks);
            var goodDec = SpdAnalyzer.DecodeBytes(fixedSpd, "sample_fixed.bin");
            var spdDiffs = SpdAnalyzer.DiffSpdBytes(fixedSpd, badSpd);
            bool spdOk = badDec.ValidFile && !badDec.AllCrcValid && fixedBlocks == 1 && goodDec.AllCrcValid
                && goodDec.CapacityMB == 16384 && goodDec.SpeedMTs == 3200 && spdDiffs.Count == 1;
            Console.WriteLine("SPD Lab Self-Test: {0} ({1}, {2}, Die={3}, Diff={4}B)", spdOk ? "PASS" : "FAIL", goodDec.GeometrySummary, goodDec.TimingSummary, goodDec.DieManufacturer, spdDiffs.Count);

            // Verify AddressMapper (Intel 12-14 & AMD Zen 3/4) + ThermalMonitor + WinPeBuilder
            var ch0Pas = AddressMapper.GenerateAddressesOnChannel(MemControllerFamily.IntelCore12to14, true, 0, 8, 0x200000000UL);
            var fakeErrs = new System.Collections.Generic.List<RamErrorRecord>();
            foreach (var pa in ch0Pas) fakeErrs.Add(new RamErrorRecord { PhysicalAddress = pa, HasPhysicalAddress = true, Expected = 0, Actual = 1 });
            var twoSticks = new System.Collections.Generic.List<RamStickInfo>
            {
                new RamStickInfo { DeviceLocator = "DIMM_A2", CapacityMB = 16384, MemoryType = "DDR5", Manufacturer = "Kingston", PartNumber = "KF560" },
                new RamStickInfo { DeviceLocator = "DIMM_B2", CapacityMB = 16384, MemoryType = "DDR5", Manufacturer = "Kingston", PartNumber = "KF560" }
            };
            var locTest = AddressMapper.Locate(fakeErrs, twoSticks, "13th Gen Intel(R) Core(TM) i5-1340P");
            bool mapOk = locTest.DominantChannel == 0 && locTest.Confidence == "Cao" && locTest.SuspectStick != null && locTest.SuspectStick.DeviceLocator == "DIMM_A2";
            var thPts = ThermalMonitor.CreateDemoHeatFault();
            var thAn = ThermalMonitor.Analyze(thPts, "Demo");
            bool thOk = thAn.Classification.Contains("NHIỆT");
            string tmpPe = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "rtp_winpe_smoke_" + Guid.NewGuid().ToString("N").Substring(0, 6));
            bool peOk = false;
            try
            {
                WinPeBuilder.CreateKit(tmpPe);
                peOk = System.IO.File.Exists(System.IO.Path.Combine(tmpPe, "startnet.cmd"))
                    && System.IO.File.Exists(System.IO.Path.Combine(tmpPe, "Tao_USB_WinPE_RamTestPro.cmd"));
            }
            finally { try { if (System.IO.Directory.Exists(tmpPe)) System.IO.Directory.Delete(tmpPe, true); } catch { } }
            Console.WriteLine("AddressMapper={0} | Thermal={1} | WinPeKit={2}", mapOk ? "PASS" : "FAIL", thOk ? "PASS" : "FAIL", peOk ? "PASS" : "FAIL");

            string report = RamTestEngine.ExportHtmlReport(
                AppDomain.CurrentDomain.BaseDirectory, machine, mem, sticks, diag, whea,
                engine.Errors, engine.PatternResults, bench, latPts,
                64, DateTime.Now - start, engine.LastAverageSpeedMBps, engine.LastRunUsedAwe, "", 0, null, goodDec, locTest, thAn, thPts);
            Console.WriteLine("FULL HTML Report ({0} tests): {1}", engine.PatternResults.Count, report);
            return ok && nativeOk && spdOk && mapOk && thOk && peOk && diag.TotalErrors == 0 && engine.PatternResults.Count == 22 && latPts.Count >= 6 ? 0 : 1;
        }
    }
}
