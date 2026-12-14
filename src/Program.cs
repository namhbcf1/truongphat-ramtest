using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace RamTestPro
{
    static class Program
    {
        [DllImport("kernel32.dll")]
        private static extern bool AttachConsole(int dwProcessId);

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
            bool winPeCli = false;
            string outDir = "";
            if (args != null && args.Length > 0)
            {
                for (int i = 0; i < args.Length; i++)
                {
                    if (args[i] == "--cli-smoke-test") return RunCliSmokeTest();
                    if (args[i] == "--provision-all") return RunProvisionAll();
                    if (args[i] == "--test-report") return RunCloudflareTestReport();
                    if (args[i] == "--test-share") return RunCloudflareShareTest();
                    if (args[i] == "--capture-ws3" && i + 1 < args.Length) { Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false); using (var mf = new MainForm(false, "")) { mf.CaptureWs3Screenshots(args[i + 1]); } return 0; }
                    if (args[i] == "--export-winpe-kit" && i + 1 < args.Length) { WinPeBuilder.CreateKit(args[i + 1]); return 0; }
                    if (args[i] == "--winpe-auto") winPeAuto = true;
                    if (args[i] == "--winpe-cli") winPeCli = true;
                    if (args[i] == "--out" && i + 1 < args.Length) { outDir = args[i + 1]; i++; }
                }
            }

            if (!string.IsNullOrEmpty(outDir))
                DiagnosticsReporter.OverrideDataDir = outDir;

            if (winPeCli)
                return RunWinPeCliMode(outDir);

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm(winPeAuto, outDir));
            return 0;
        }

        /// <summary>
        /// Headless console fallback for WinPE boot when GPU/WinForms cannot initialize.
        /// Runs MAX 100% RAM across all 22 algorithms, exports HTML + BadMemoryList + Offline Cloud queue straight to USB!
        /// </summary>
        private static int RunWinPeCliMode(string outDir)
        {
            try { AttachConsole(-1); } catch { }
            string saveDir = !string.IsNullOrEmpty(outDir) ? outDir : AppDomain.CurrentDomain.BaseDirectory;
            try { Directory.CreateDirectory(saveDir); } catch { }

            Console.WriteLine();
            Console.WriteLine("=== RAMTEST PRO v{0} — WINPE CLI FALLBACK (MAX 100% RAM · 22 BAI) ===", Updater.CurrentVersion);
            AweMemoryManager.TryEnableLockMemoryPrivilege();
            NativeMemoryOps.SelfTest();
            var machine = HardwareInfo.GetMachineInfo();
            var mem = HardwareInfo.GetMemoryStatus();
            var sticks = HardwareInfo.GetSmbiosRamSticks();
            Console.WriteLine("CPU: {0} ({1}T) | RAM: {2:0.##} GB | AWE={3} | Native={4}",
                machine.CpuName, machine.LogicalProcessors, mem.TotalGB, AweMemoryManager.HasLockMemoryPrivilege, NativeMemoryOps.StatusText);

            var engine = new RamTestEngine();
            engine.OnLog += msg => Console.WriteLine(msg);
            using (var therm = new ThermalMonitor())
            {
                DateTime start = DateTime.Now;
                therm.Start(() => engine.Errors.Count, 2000);
                bool ok = engine.RunTestAsync(0, Math.Max(1, Environment.ProcessorCount), 1, TestMode.Deep, true, CancellationToken.None, "WINPE-CLI").GetAwaiter().GetResult();
                therm.Stop();

                var thermSamples = therm.Snapshot();
                var thermAn = ThermalMonitor.Analyze(thermSamples, therm.SourceName);
                var diag = engine.AnalyzeErrors(new WheaErrorSummary(), sticks.Count);
                var loc = AddressMapper.Locate(engine.Errors, sticks, machine.CpuName);
                Console.WriteLine("KET QUA: {0}", diag.Verdict);
                if (loc.ErrorsWithPhysical > 0) Console.WriteLine("DINH VI KENH/RANK: {0}", loc.Verdict);

                string htmlPath = RamTestEngine.ExportHtmlReport(
                    saveDir, machine, mem, sticks, diag, new WheaErrorSummary(),
                    engine.Errors, engine.PatternResults, engine.LastBenchmark, engine.LastLatencyLadder,
                    engine.LastActualTestedMB, DateTime.Now - start, engine.LastAverageSpeedMBps, engine.LastRunUsedAwe,
                    "WINPE-CLI", engine.LastReclaimedMB, null, null, loc, thermAn, thermSamples);
                Console.WriteLine("Da luu bao cao HTML ra USB: {0}", htmlPath);

                if (diag.FaultyPhysicalPages.Count > 0)
                {
                    string bat = Path.Combine(saveDir, "CachLy_RAM_Hong.bat");
                    File.WriteAllText(bat, AweMemoryManager.BuildBadMemoryScript(diag.FaultyPhysicalPages));
                    Console.WriteLine("Da luu script khoa PFN loi: {0}", bat);
                }

                // Queue report offline (or upload immediately if WinPE has Ethernet)
                DiagnosticsReporter.UploadFullReportAsync(new FullReportContext
                {
                    CaseId = "WINPE-CLI",
                    RunStatus = diag.TotalErrors > 0 ? "FAIL" : "PASS",
                    ModeName = "WinPE CLI MAX 100% (22 bài)",
                    Machine = machine, Memory = mem, Sticks = sticks, Diagnosis = diag,
                    Whea = new WheaErrorSummary(), Errors = engine.Errors, Patterns = engine.PatternResults,
                    Benchmark = engine.LastBenchmark, Latency = engine.LastLatencyLadder,
                    TestedMB = engine.LastActualTestedMB, CoveragePct = engine.LastCoveragePercent,
                    ReclaimedMB = engine.LastReclaimedMB, AvgSpeedMBps = engine.LastAverageSpeedMBps,
                    DurationSeconds = (DateTime.Now - start).TotalSeconds, UsedAwe = engine.LastRunUsedAwe,
                    DimmLocate = loc, ThermalSummary = thermAn, ThermalSamples = thermSamples
                }, true).GetAwaiter().GetResult();

                return ok && diag.TotalErrors == 0 ? 0 : 2;
            }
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

            // 2) Upload a simulated FAIL report (Chip C1 + Channel/Rank Locate + Heat Fault + SPD Dump + XMP + BSOD)
            engine.InjectDemoScenario(0);
            var demoSpd = SpdAnalyzer.DecodeBytes(SpdAnalyzer.CreateSampleDdr4Spd(true), "Kingston_DDR4_3200_LoiCRC.bin");
            var demoLocate = AddressMapper.Locate(engine.Errors, sticks, machine.CpuName);
            var demoThermPts = ThermalMonitor.CreateDemoHeatFault();
            var demoTherm = ThermalMonitor.Analyze(demoThermPts, "Demo (LibreHardwareMonitor)");
            var demoBsod = new BsodHistoryReport { ScannedDays = 30, MinidumpFilesFound = 1, RamRelatedCount = 1, Summary = "⚠ Ghi nhận 1 lần BSOD 0x0000001A (MEMORY_MANAGEMENT) nghi RAM trong 30 ngày." };
            var ent0 = MinidumpAnalyzer.ParseRawDumpHeaderBytes(MinidumpAnalyzer.CreateSyntheticKernelDump64(0x1A, 0x41792UL), "Mini_Demo_0x1A.dmp", DateTime.Now.AddHours(-2));
            if (ent0 != null) demoBsod.Entries.Add(ent0);
            var diagFail = engine.AnalyzeErrors(new WheaErrorSummary(), sticks, demoSpd, demoLocate, demoTherm, demoBsod);
            var resFail = DiagnosticsReporter.UploadFullReportAsync(new FullReportContext
            {
                CaseId = "TP-DEMO-FAIL-C1",
                RunStatus = "FAIL",
                ModeName = "∞ Không giới hạn · 23 bài (C1 + iGPU DMA + Kênh + Nhiệt + SPD + BSOD)",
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
                ThermalSamples = demoThermPts,
                BsodReport = demoBsod,
                GpuStress = engine.LastGpuStress,
                RepairState = "chip_replaced",
                TechNote = "Đã thay chip C1 (Micron) & burn-in lại 4 vòng PASS"
            }, false).GetAwaiter().GetResult();
            Console.WriteLine("Share FAIL Report: {0} | Code={1} | Url={2} | TokenLen={3}",
                resFail.Success ? "PASS" : "FAIL", resFail.Code, resFail.Url,
                resFail.EditToken != null ? resFail.EditToken.Length : 0);

            if (resFail.Success && !string.IsNullOrEmpty(resFail.EditToken))
            {
                bool metaOk = DiagnosticsReporter.UpdateReportMetaAsync(resFail.Code, resFail.EditToken, "warranty_done", "Đã thay chip C1 (Micron) & hoàn tất bảo hành 4 vòng PASS").GetAwaiter().GetResult();
                Console.WriteLine("UpdateReportMeta: {0}", metaOk ? "PASS" : "FAIL");
                var sns = new System.Collections.Generic.List<string>();
                foreach (var s in sticks) if (!string.IsNullOrEmpty(s.SerialNumber)) sns.Add(s.SerialNumber);
                if (sns.Count > 0)
                {
                    var snHist = DiagnosticsReporter.QuerySerialHistoryAsync(sns).GetAwaiter().GetResult();
                    Console.WriteLine("SerialHistory matches for {0}: {1}", string.Join(",", sns), snHist.Count);
                }
            }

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
                var pre = WinPeBuilder.RunPreflight();
                WinPeBuilder.CreateKit(tmpPe);
                var verIncomplete = WinPeBuilder.VerifyMedia(tmpPe); // should detect missing boot.wim & EFI
                // Create synthetic valid media layout to verify VerifyMedia PASS branch too
                string tmpMedia = System.IO.Path.Combine(tmpPe, "mock_usb");
                Directory.CreateDirectory(Path.Combine(tmpMedia, @"EFI\Boot"));
                Directory.CreateDirectory(Path.Combine(tmpMedia, "sources"));
                Directory.CreateDirectory(Path.Combine(tmpMedia, "RamTestPro"));
                File.WriteAllBytes(Path.Combine(tmpMedia, @"EFI\Boot\bootx64.efi"), new byte[64]);
                File.WriteAllBytes(Path.Combine(tmpMedia, "bootmgr.efi"), new byte[64]);
                File.WriteAllBytes(Path.Combine(tmpMedia, @"sources\boot.wim"), new byte[1024]); // <180MB triggers size check
                File.Copy(Path.Combine(tmpPe, @"RamTestPro\RamTestPro.exe"), Path.Combine(tmpMedia, @"RamTestPro\RamTestPro.exe"), true);
                var verMock = WinPeBuilder.VerifyMedia(tmpMedia);
                string psSingle = WinPeBuilder.BuildUsbFlashPsScript(@"C:\test.iso", 9, false);
                string psDual = WinPeBuilder.BuildUsbFlashPsScript(@"C:\test.iso", 9, true);
                peOk = pre.Checks.Count >= 7
                    && File.Exists(Path.Combine(tmpPe, "startnet.cmd"))
                    && File.Exists(Path.Combine(tmpPe, "Tao_USB_WinPE_RamTestPro.cmd"))
                    && File.Exists(Path.Combine(tmpPe, "Cai_ADK_Nhanh.cmd"))
                    && File.Exists(Path.Combine(tmpPe, @"RamTestPro\SHA256.txt"))
                    && !verIncomplete.AllPassed
                    && verMock.Checks.Count >= 3
                    && psSingle.Contains("diskpart.exe") && psSingle.Contains("robocopy.exe") && psSingle.Contains("Write-VolumeCache")
                    && psDual.Contains("create partition primary size=4096") && psDual.Contains("format fs=ntfs quick");
            }
            finally { try { if (System.IO.Directory.Exists(tmpPe)) System.IO.Directory.Delete(tmpPe, true); } catch { } }
            Console.WriteLine("AddressMapper={0} | Thermal={1} | WinPeKit={2}", mapOk ? "PASS" : "FAIL", thOk ? "PASS" : "FAIL", peOk ? "PASS" : "FAIL");

            // Verify v2.5.0: Address-Line Detector, XMP Detector, Minidump Parser, Stick Wizard, QR Code & ColdToHotSoak
            var synthAddr = AddressLineFaultDetector.CreateSyntheticAddressLineErrors(0x214A00000UL);
            var addrRes = AddressLineFaultDetector.Analyze(synthAddr);
            bool addrOk = addrRes.Applicable && addrRes.IsSuspect && addrRes.SuspectBit == 17;

            var xmpSticks = new System.Collections.Generic.List<RamStickInfo> {
                new RamStickInfo { DeviceLocator = "A2", MemoryType = "DDR5", SpeedMHz = 6400 },
                new RamStickInfo { DeviceLocator = "B2", MemoryType = "DDR5", SpeedMHz = 6400 }
            };
            var xmpFakeDiag = new FaultDiagnosis { TotalErrors = 8, LaneErrorCounts = new long[] { 2, 2, 0, 2, 0, 2, 0, 0 } };
            var xmpRes = XmpOverclockDetector.Analyze(xmpSticks, null, xmpFakeDiag);
            bool xmpOk = xmpRes.IsOverclocked && xmpRes.LikelyOcInstability;

            byte[] synthDump = MinidumpAnalyzer.CreateSyntheticKernelDump64(0x1A, 0x41792UL);
            var bsodEnt = MinidumpAnalyzer.ParseRawDumpHeaderBytes(synthDump, "Mini_Test.dmp", DateTime.Now);
            var bsodLive = MinidumpAnalyzer.ScanSystem(30);
            bool dumpOk = bsodEnt != null && bsodEnt.BugCheckCode == 0x1A && bsodEnt.IsRamLikely && bsodEnt.Name == "MEMORY_MANAGEMENT" && bsodLive != null;

            var wiz = new StickIsolationWizard { Mode = 0 };
            wiz.RunA = new WizardRunSnapshot { Recorded = true, TotalErrors = 5, DominantChannel = 0, LanesSummary = "C1" };
            wiz.RunB = new WizardRunSnapshot { Recorded = true, TotalErrors = 5, DominantChannel = 1, LanesSummary = "C1" };
            string wizStick = wiz.Evaluate();
            wiz.RunB = new WizardRunSnapshot { Recorded = true, TotalErrors = 5, DominantChannel = 0, LanesSummary = "C1" };
            string wizSlot = wiz.Evaluate();
            bool wizOk = wizStick.Contains("THANH RAM") && wizSlot.Contains("KHE CẮM");

            bool[,] qrMat = QrCodeGenerator.EncodeText("https://ramtestpro-reports.bangachieu2.workers.dev/r/TP-8K4M2P");
            string qrSvg = QrCodeGenerator.ToSvg("https://ramtestpro-reports.bangachieu2.workers.dev/r/TP-8K4M2P", 104);
            bool qrOk = qrMat != null && qrMat.GetLength(0) >= 29
                && qrMat[0, 0] && qrMat[0, 6] && qrMat[6, 0] && !qrMat[1, 1] && qrMat[3, 3]
                && qrSvg.Contains("<svg") && qrSvg.Contains("<path");
            bool coldOk = engine.GetPatternsForMode(TestMode.ColdToHotSoak).Count >= 23;
            Console.WriteLine("v2.5.0 Self-Test: AddrLine={0} | XMP={1} | Minidump={2} | Wizard={3} | QR={4} | ColdToHot={5}",
                addrOk ? "PASS" : "FAIL", xmpOk ? "PASS" : "FAIL", dumpOk ? "PASS" : "FAIL",
                wizOk ? "PASS" : "FAIL", qrOk ? "PASS" : "FAIL", coldOk ? "PASS" : "FAIL");

            // Verify v2.6.0: GPU Shared-VRAM DMA, RDTSC Row-Conflict Prober, 7 CPU Families, Instant BSOD Fault Checkpoint Recovery, Deep SMBIOS
            var gpuProbe = GpuSharedRamStressor.Probe();
            var gpuRes = engine.LastGpuStress;
            bool gpuOk = gpuRes != null && gpuRes.BytesTransferred > 0 && gpuRes.ErrorsFound == 0;
            var rdtscCal = AddressMapper.ProbeHardwareRowConflict();
            bool rdtscOk = rdtscCal != null && rdtscCal.Supported && rdtscCal.BaseCycles > 0;
            bool famOk = AddressMapper.DetectFamily("Intel(R) Core(TM) i7-10700K") == MemControllerFamily.IntelCore8to11
                && AddressMapper.DetectFamily("Intel(R) Core(TM) Ultra 7 155H") == MemControllerFamily.IntelCoreUltra
                && AddressMapper.DetectFamily("AMD Ryzen 5 3600 6-Core") == MemControllerFamily.AmdZen2
                && AddressMapper.DetectFamily("AMD Ryzen 9 9950X 16-Core") == MemControllerFamily.AmdZen5;
            bool smbiosOk = HardwareInfo.CleanSerialNumber("00000000") == "" && HardwareInfo.CleanSerialNumber("AB12CD34") == "AB12CD34";

            bool ckptOk = false;
            try
            {
                FlightRecorder.MarkRunStart("SMOKE-REC", 128, 1, "Own Address");
                var ckErrs = new System.Collections.Generic.List<RamErrorRecord> {
                    new RamErrorRecord { Timestamp = DateTime.Now, PatternName = "Own Address", VirtualAddress = 0x1000UL, PhysicalAddress = 0x200000UL, HasPhysicalAddress = true, Expected = 0UL, Actual = 4UL }
                };
                FlightRecorder.SaveInstantFaultCheckpoint("SMOKE-REC", 128, 1, "Own Address", 1, ckErrs, new ulong[] { 0x200000UL });
                var recov = FlightRecorder.RecoverInterruptedSession();
                ckptOk = recov != null && recov.HasRecovery && recov.CaseId == "SMOKE-REC" && recov.Errors.Count == 1 && recov.FaultyPfns.Count == 1 && recov.Errors[0].Actual == 4UL;
            }
            finally { FlightRecorder.MarkCleanExit(); }

            Console.WriteLine("v2.6.0 Self-Test: GpuDma={0} ({1}, {2:0.00} GB/s) | RDTSC={3} ({4:0.0}->{5:0.0} cyc) | 7CpuFam={6} | Smbios={7} | BsodCkpt={8}",
                gpuOk ? "PASS" : "FAIL", gpuProbe.BackendLabel, gpuRes != null ? gpuRes.ThroughputGBps : 0,
                rdtscOk ? "PASS" : "FAIL", rdtscCal.BaseCycles, rdtscCal.PeakConflictCycles,
                famOk ? "PASS" : "FAIL", smbiosOk ? "PASS" : "FAIL", ckptOk ? "PASS" : "FAIL");

            // Verify v2.7.0: No-POST DRAM IC Marking Decoder + 12 JEDEC Donor SPD Presets + Hardware Bridge Safety Guard
            var icD4 = DonorSpdGenerator.DecodeIcMarking("K4A8G085WC-BCTD", 8, false);
            var icD5 = DonorSpdGenerator.DecodeIcMarking("H5CG48AGBDX018", 8, false);
            var icD3 = DonorSpdGenerator.DecodeIcMarking("MT41K512M8DA-125", 16, true);
            var icFb = DonorSpdGenerator.DecodeIcMarking("D9ZFW", 8, false);
            bool icOk = icD4.Recognized && icD4.DramGeneration == "DDR4" && icD4.CalculatedCapacityMB == 8192 && icD4.SpeedMTs == 2666
                && icD5.Recognized && icD5.DramGeneration == "DDR5" && icD5.CalculatedCapacityMB == 16384 && icD5.SpeedMTs == 5600
                && icD3.Recognized && icD3.DramGeneration == "DDR3" && icD3.CalculatedCapacityMB == 8192 && icD3.SpeedMTs == 1600 && icD3.IsLowVoltageDdr3L
                && icFb.Recognized && icFb.DramGeneration == "DDR4" && icFb.SpeedMTs == 3200;

            var presets = DonorSpdGenerator.GetPresets();
            int presetPass = 0;
            for (int i = 0; i < presets.Count; i++)
            {
                byte[] bin = DonorSpdGenerator.BuildJedecSpd(presets[i]);
                var dec = SpdAnalyzer.DecodeBytes(bin, presets[i].PresetId + ".bin");
                if (dec.ValidFile && dec.AllCrcValid && dec.LinterWarnings.Count == 0 && dec.CapacityMB > 0 && dec.SpeedMTs >= 1333)
                    presetPass++;
            }
            bool donorOk = presets.Count == 12 && presetPass == presets.Count;

            var targets = SpdHardwareBridge.DiscoverTargets();
            var ddr5Guard = SpdHardwareBridge.ReadSpd(new SpdBridgeTarget { Type = SpdBridgeTargetType.Ch341AUsb, Id = "CH341:0", CliArg = "0" }, 0x50, 1024, false);
            bool bridgeOk = targets.Count >= 2 && !ddr5Guard.Success && ddr5Guard.Message.Contains("DDR5");
            Console.WriteLine("v2.7.0 Self-Test: IcDecoder={0} | DonorPresets={1} ({2}/{3}) | HwBridge={4}",
                icOk ? "PASS" : "FAIL", donorOk ? "PASS" : "FAIL", presetPass, presets.Count, bridgeOk ? "PASS" : "FAIL");

            // Verify v2.8.0: Out-of-the-box embedded CH341 x64 DLL + SPD-RW + Clean Workspace (no tools/spd_backups clutter in workspace root)
            AutoProvisioner.EnsureEmbeddedExtracted();
            string embDll = SpdHardwareBridge.FindCh341DllPath();
            bool embChOk = !string.IsNullOrEmpty(embDll) && File.Exists(embDll);
            bool embRwOk = SpdHardwareBridge.IsSpdRwInstalled();
            bool cleanWsOk = !Directory.Exists(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "tools"))
                && !Directory.Exists(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "spd_backups"));
            Console.WriteLine("v2.8.0 Self-Test: EmbeddedCh341Dll={0} | EmbeddedSpdRw={1} | CleanWorkspace={2}",
                embChOk ? "PASS" : "FAIL", embRwOk ? "PASS" : "FAIL", cleanWsOk ? "PASS" : "FAIL");

            string report = RamTestEngine.ExportHtmlReport(
                AppDomain.CurrentDomain.BaseDirectory, machine, mem, sticks, diag, whea,
                engine.Errors, engine.PatternResults, bench, latPts,
                64, DateTime.Now - start, engine.LastAverageSpeedMBps, engine.LastRunUsedAwe, "", 0, null, goodDec, locTest, thAn, thPts,
                bsodLive, "https://ramtestpro-reports.bangachieu2.workers.dev/r/TP-SMOKE1");
            Console.WriteLine("FULL HTML Report ({0} tests): {1}", engine.PatternResults.Count, report);
            return ok && nativeOk && spdOk && mapOk && thOk && peOk && addrOk && xmpOk && dumpOk && wizOk && qrOk && coldOk
                && gpuOk && rdtscOk && famOk && smbiosOk && ckptOk && icOk && donorOk && bridgeOk && embChOk && embRwOk && cleanWsOk
                && diag.TotalErrors == 0 && engine.PatternResults.Count == 23 && latPts.Count >= 6 ? 0 : 1;
        }

        private static int RunProvisionAll()
        {
            Console.WriteLine("=== RAMTEST PRO v{0} FULL AUTO-PROVISIONER ===", Updater.CurrentVersion);
            string summary = AutoProvisioner.EnsureAllDriversAndEngines(true, Console.WriteLine);
            Console.WriteLine("--- SUMMARY ---");
            Console.WriteLine(AutoProvisioner.GetProvisioningSummary());
            bool ok = !string.IsNullOrEmpty(SpdHardwareBridge.FindCh341DllPath()) && SpdHardwareBridge.IsSpdRwInstalled();
            return ok ? 0 : 1;
        }
    }
}
