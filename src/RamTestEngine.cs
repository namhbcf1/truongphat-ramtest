using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace RamTestPro
{
    public enum TestMode
    {
        Quick,          // Nhanh: 4 bài (OwnAddr, March C-, Checkerboard, Random)
        Standard,       // Chuẩn: 7 bài
        Deep,           // Sâu: Đủ 22 bài bán dẫn + OC + Signal Integrity
        Extreme,        // Cực hạn: Chạy liên tục 22 bài ép nhiệt tới khi bấm Dừng
        ColdToHotSoak   // Lạnh -> Nóng: Quét nguội tức thì + Ép nhiệt IMC/AVX2 + Deep Bit-Fade 25s
    }

    public class RamErrorRecord
    {
        public DateTime Timestamp;
        public string PatternName;
        public ulong VirtualAddress;
        public ulong PhysicalAddress; // 0 if unavailable (non-AWE)
        public bool HasPhysicalAddress;
        public ulong Expected;
        public ulong Actual;
        public ulong XorMask { get { return Expected ^ Actual; } }

        public string FlipDirection
        {
            get
            {
                ulong zeroToOne = (~Expected) & Actual;
                ulong oneToZero = Expected & (~Actual);
                if (zeroToOne != 0 && oneToZero == 0) return "0→1 (Stuck-1)";
                if (oneToZero != 0 && zeroToOne == 0) return "1→0 (Stuck-0)";
                return "0↔1 (Hỗn hợp)";
            }
        }

        public string FaultyBitsText
        {
            get
            {
                var bits = new List<int>();
                ulong mask = XorMask;
                for (int b = 0; b < 64; b++)
                    if (((mask >> b) & 1UL) != 0) bits.Add(b);
                return string.Join(",", bits);
            }
        }

        public string FaultyLanesText
        {
            get
            {
                var lanes = new List<string>();
                ulong mask = XorMask;
                for (int lane = 0; lane < 8; lane++)
                    if (((mask >> (lane * 8)) & 0xFFUL) != 0) lanes.Add("C" + (lane + 1));
                return string.Join(",", lanes);
            }
        }
    }

    public class TestProgressSnapshot
    {
        public int CurrentPass;
        public int TotalPasses;
        public string CurrentPattern;
        public double ProgressPercent;
        public double SpeedMBps;
        public TimeSpan Elapsed;
        public long TotalErrors;
        public long BytesProcessed;
        public bool UsingAwePhysical;
        public bool UsingNativeCacheBypass;
    }

    public class BenchmarkResult
    {
        public double WriteGBps;
        public double ReadGBps;
        public double CopyGBps;
        public double TheoreticalGBps;
    }

    public class PatternRunResult
    {
        public int PassNumber;
        public string PatternName;
        public double DurationSeconds;
        public long ErrorsFound;
        public bool Passed { get { return ErrorsFound == 0; } }
    }

    public class LatencyPoint
    {
        public string Label;
        public int SizeKB;
        public double LatencyNs;
        public string TierHint;
    }

    public class FaultDiagnosis
    {
        public long TotalErrors;
        public int UniqueAddresses;
        public ulong CombinedXorMask;
        public long[] LaneErrorCounts = new long[8];
        public int HealthScore = 100;
        public string FaultClassification = "Ổn định";
        public string Verdict;
        public List<string> Details = new List<string>();
        public List<string> Recommendations = new List<string>();
        public List<ulong> FaultyPhysicalPages = new List<ulong>();
        public AddressLineFaultResult AddressLineCheck;
        public XmpOverclockResult XmpCheck;
        public List<string> DecisionTreeSteps = new List<string>();
    }

    public class RamTestEngine
    {
        private readonly ConcurrentQueue<RamErrorRecord> _errors = new ConcurrentQueue<RamErrorRecord>();
        private readonly ConcurrentDictionary<ulong, byte> _faultyPhysicalPages = new ConcurrentDictionary<ulong, byte>();
        private readonly List<PatternRunResult> _patternResults = new List<PatternRunResult>();
        private long _totalErrors;
        private long _bytesProcessed;
        private int _firstErrorAlerted;
        private int _lastCheckpointTick;
        private string _activeCaseId = "";
        private int _activePass = 1;
        private string _activePattern = "";

        public bool EnableSoundAlerts = true;
        public int EarlyStopErrorLimit = 0;

        public event Action<TestProgressSnapshot> OnProgress;
        public event Action<RamErrorRecord> OnErrorFound;
        public event Action<string> OnLog;

        public IReadOnlyList<RamErrorRecord> Errors { get { return _errors.ToArray(); } }
        public IReadOnlyList<PatternRunResult> PatternResults { get { return _patternResults.ToArray(); } }
        public bool LastRunUsedAwe { get; private set; }
        public double LastAverageSpeedMBps { get; private set; }
        public long LastReclaimedMB { get; private set; }
        public ulong LastActualTestedMB { get; private set; }
        public double LastCoveragePercent { get; private set; }
        public BenchmarkResult LastBenchmark { get; set; }
        public List<LatencyPoint> LastLatencyLadder { get; set; }
        public GpuStressPassResult LastGpuStress { get; set; }

        public void RestoreRecoveredErrors(IEnumerable<RamErrorRecord> errs, IEnumerable<ulong> pfns, ulong testedMB)
        {
            RamErrorRecord dummy;
            while (_errors.TryDequeue(out dummy)) { }
            _faultyPhysicalPages.Clear();
            Interlocked.Exchange(ref _totalErrors, 0);
            if (testedMB > 0) LastActualTestedMB = testedMB;
            if (pfns != null)
                foreach (ulong p in pfns) _faultyPhysicalPages.TryAdd(p & ~0xFFFUL, 1);
            if (errs != null)
            {
                foreach (var e in errs)
                {
                    if (e == null) continue;
                    Interlocked.Increment(ref _totalErrors);
                    if (e.HasPhysicalAddress) _faultyPhysicalPages.TryAdd(e.PhysicalAddress & ~0xFFFUL, 1);
                    _errors.Enqueue(e);
                    var h = OnErrorFound;
                    if (h != null) h(e);
                }
            }
        }

        private void Log(string msg)
        {
            var h = OnLog;
            if (h != null) h(string.Format("[{0:HH:mm:ss}] {1}", DateTime.Now, msg));
        }

        private void RecordError(string pattern, AllocatedMemoryBlock block, ulong virtualAddr, ulong expected, ulong actual)
        {
            long errNum = Interlocked.Increment(ref _totalErrors);
            ulong phys = 0;
            bool hasPhys = block != null && block.TryTranslateToPhysical(virtualAddr, out phys);
            if (hasPhys) _faultyPhysicalPages.TryAdd(phys & ~0xFFFUL, 1);

            if (_errors.Count < 2000)
            {
                var rec = new RamErrorRecord
                {
                    Timestamp = DateTime.Now,
                    PatternName = pattern,
                    VirtualAddress = virtualAddr,
                    PhysicalAddress = phys,
                    HasPhysicalAddress = hasPhys,
                    Expected = expected,
                    Actual = actual
                };
                _errors.Enqueue(rec);
                var h = OnErrorFound;
                if (h != null) h(rec);
            }

            if (EnableSoundAlerts && Interlocked.CompareExchange(ref _firstErrorAlerted, 1, 0) == 0)
            {
                Task.Run(() =>
                {
                    try { Console.Beep(1400, 140); Console.Beep(1850, 140); Console.Beep(2200, 200); } catch { }
                });
            }

            int nowTick = Environment.TickCount;
            if (errNum == 1 || errNum == 4 || errNum == 16 || errNum == 64 || Math.Abs(nowTick - _lastCheckpointTick) > 3000)
            {
                _lastCheckpointTick = nowTick;
                FlightRecorder.SaveInstantFaultCheckpoint(_activeCaseId, LastActualTestedMB, _activePass, pattern, errNum, _errors.ToArray(), _faultyPhysicalPages.Keys);
            }
        }

        public List<string> GetPatternsForMode(TestMode mode)
        {
            switch (mode)
            {
                case TestMode.Quick:
                    return new List<string> {
                        "Own Address (CLFLUSH)",
                        "March C- (10N • CLFLUSH)",
                        "Checkerboard (AVX2/MOVNTI)",
                        "Mirror Move & Random Stride (TM5)"
                    };
                case TestMode.Standard:
                    return new List<string> {
                        "Own Address (CLFLUSH)",
                        "March C- (10N • CLFLUSH)",
                        "March LR (14N • Linked Faults)",
                        "Solid Bits (AVX2/MOVNTI)",
                        "Checkerboard (AVX2/MOVNTI)",
                        "Row-Miss / Bank Thrashing (8KB/16KB)",
                        "Many-Sided Rowhammer (8-Row TRR)",
                        "Mirror Move & Random Stride (TM5)",
                        "FFT / VT3 Butterfly (y-cruncher)"
                    };
                case TestMode.ColdToHotSoak:
                    // Fast cold sweep BEFORE DIMMs heat up -> full thermal load -> extended Bit Fade soak
                    return new List<string> {
                        "Own Address (CLFLUSH)",
                        "March C- (10N • CLFLUSH)",
                        "Row-Miss / Bank Thrashing (8KB/16KB)",
                        "March SS (22N • RDF/DRDF)",
                        "March LR (14N • Linked Faults)",
                        "March RAW (26N • Read-After-Write)",
                        "GALPAT Window (Sense Amplifier)",
                        "Solid Bits (AVX2/MOVNTI+CLFLUSH)",
                        "Checkerboard (AVX2/MOVNTI+CLFLUSH)",
                        "Walking Ones/Zeros",
                        "Moving Inversions 64-bit (CLFLUSH)",
                        "Random 64-bit (Xorshift64*)",
                        "Block Move",
                        "Modulo-20 (Nhiễu ô nhớ)",
                        "Many-Sided Rowhammer (8-Row TRR)",
                        "SSO / SSN (0x00↔0xFF • Vdroop)",
                        "PRBS31 Victim-Aggressor (Crosstalk)",
                        "AVX2 VMOVNTDQ Saturation (IMC)",
                        "Atomic Contention & False Sharing",
                        "Mirror Move & Random Stride (TM5)",
                        "FFT / VT3 Butterfly (y-cruncher)",
                        "iGPU Shared-VRAM & Write-Combine DMA",
                        "Thermal-Loaded Bit Fade (Rò điện tích)"
                    };
                default:
                    // Full 23 Semiconductor + OC + Signal Integrity + iGPU Shared-VRAM Suite
                    return new List<string> {
                        "Own Address (CLFLUSH)",
                        "March C- (10N • CLFLUSH)",
                        "March SS (22N • RDF/DRDF)",
                        "March LR (14N • Linked Faults)",
                        "March RAW (26N • Read-After-Write)",
                        "GALPAT Window (Sense Amplifier)",
                        "Solid Bits (AVX2/MOVNTI+CLFLUSH)",
                        "Checkerboard (AVX2/MOVNTI+CLFLUSH)",
                        "Walking Ones/Zeros",
                        "Moving Inversions 64-bit (CLFLUSH)",
                        "Random 64-bit (Xorshift64*)",
                        "Block Move",
                        "Modulo-20 (Nhiễu ô nhớ)",
                        "Row-Miss / Bank Thrashing (8KB/16KB)",
                        "Many-Sided Rowhammer (8-Row TRR)",
                        "SSO / SSN (0x00↔0xFF • Vdroop)",
                        "PRBS31 Victim-Aggressor (Crosstalk)",
                        "AVX2 VMOVNTDQ Saturation (IMC)",
                        "Atomic Contention & False Sharing",
                        "Mirror Move & Random Stride (TM5)",
                        "FFT / VT3 Butterfly (y-cruncher)",
                        "iGPU Shared-VRAM & Write-Combine DMA",
                        "Thermal-Loaded Bit Fade (Rò điện tích)"
                    };
            }
        }

        public async Task<bool> RunTestAsync(ulong totalMB, int threadCount, int totalPasses, TestMode mode, bool preferAwe, CancellationToken ct, string caseId = "")
        {
            RamErrorRecord dummy;
            while (_errors.TryDequeue(out dummy)) { }
            _faultyPhysicalPages.Clear();
            _patternResults.Clear();
            Interlocked.Exchange(ref _totalErrors, 0);
            Interlocked.Exchange(ref _bytesProcessed, 0);
            Interlocked.Exchange(ref _firstErrorAlerted, 0);
            _lastCheckpointTick = Environment.TickCount;
            _activeCaseId = caseId ?? "";
            LastAverageSpeedMBps = 0;
            LastReclaimedMB = 0;
            LastActualTestedMB = 0;
            LastCoveragePercent = 0;
            LastGpuStress = null;

            if (threadCount < 1) threadCount = 1;
            bool isUnlimited = (mode == TestMode.Extreme || totalPasses <= 0);

            // Smart MAX 100% RAM Allocator: purge Windows Standby List & Idle Working Sets first!
            if (totalMB == 0)
            {
                Log("[MAX 100%] Đang giải phóng Standby Cache & Working Set của Windows để lấy tối đa RAM...");
                LastReclaimedMB = AweMemoryManager.PurgeStandbyAndWorkingSets();
                if (LastReclaimedMB > 0)
                    Log(string.Format("[MAX 100%] Đã thu hồi thêm +{0} MB RAM vật lý từ Windows Standby/WorkingSet!", LastReclaimedMB));
            }

            var memStatus = HardwareInfo.GetMemoryStatus();
            ulong totalPhysMB = memStatus.TotalPhysicalBytes / (1024UL * 1024UL);
            ulong maxClaimableMB = memStatus.AvailableMB > 192 ? memStatus.AvailableMB - 192 : Math.Max(64UL, memStatus.AvailableMB / 2);
            if (totalMB == 0 || totalMB >= maxClaimableMB)
            {
                totalMB = maxClaimableMB;
                Log(string.Format("[MAX 100%] Cấp phát tối đa: {0} MB / {1} MB tổng RAM (trống {2} MB, chừa 192 MB cho Windows).", totalMB, totalPhysMB, memStatus.AvailableMB));
            }

            var patterns = GetPatternsForMode(mode);
            ulong totalBytes = totalMB * 1024UL * 1024UL;
            ulong chunkBytes = (totalBytes / (ulong)threadCount) & ~4095UL;
            if (chunkBytes < 1024UL * 1024UL) chunkBytes = 1024UL * 1024UL;

            var blocks = new List<AllocatedMemoryBlock>();
            int aweBlocks = 0;

            try
            {
                Log(string.Format("Đang cấp phát {0} MB RAM trên {1} luồng (Cache-Bypass: {2})...", totalMB, threadCount, NativeMemoryOps.StatusText));
                for (int i = 0; i < threadCount; i++)
                {
                    var blk = AweMemoryManager.AllocateBestAvailable(chunkBytes, preferAwe);
                    if (blk == null && chunkBytes > 32UL * 1024UL * 1024UL)
                        blk = AweMemoryManager.AllocateBestAvailable((chunkBytes / 2UL) & ~4095UL, preferAwe);
                    if (blk == null && chunkBytes > 64UL * 1024UL * 1024UL)
                        blk = AweMemoryManager.AllocateBestAvailable((chunkBytes / 4UL) & ~4095UL, preferAwe);
                    if (blk == null)
                    {
                        Log(string.Format("Đã đạt trần RAM vật lý ở luồng #{0}. Chạy tối đa với {1} luồng.", i + 1, blocks.Count));
                        break;
                    }
                    if (blk.IsAwePhysical) aweBlocks++;
                    blocks.Add(blk);
                }

                if (blocks.Count == 0)
                {
                    Log("Lỗi: Không thể cấp phát bộ nhớ để test.");
                    DiagnosticsReporter.ReportAsync("alloc_error", "Failed to allocate any RAM block");
                    return false;
                }

                LastRunUsedAwe = (aweBlocks > 0);
                ulong actualBytes = 0;
                foreach (var b in blocks) actualBytes += b.ByteLength;
                ulong actualMB = actualBytes / (1024UL * 1024UL);
                LastActualTestedMB = actualMB;
                LastCoveragePercent = totalPhysMB > 0 ? Math.Min(100.0, (actualMB * 100.0) / totalPhysMB) : 0;

                Log(string.Format("Đã khóa tối đa {0} MB ({1:0.0}% của {2} MB tổng RAM, {3} luồng) • {4}.",
                    actualMB, LastCoveragePercent, totalPhysMB, blocks.Count,
                    LastRunUsedAwe ? "AWE Physical RAM (PFN thật)" : "VirtualAlloc x64"));

                FlightRecorder.MarkRunStart(caseId, actualMB, 1, patterns[0]);

                Stopwatch sw = Stopwatch.StartNew();
                int pass = 0;
                int totalSteps = isUnlimited ? patterns.Count : Math.Max(1, totalPasses * patterns.Count);
                int completedSteps = 0;

                while (!ct.IsCancellationRequested && (isUnlimited || pass < totalPasses))
                {
                    pass++;
                    Log(string.Format("--- Vòng {0}{1} ---", pass, isUnlimited ? " (∞ Không giới hạn)" : "/" + totalPasses));

                    foreach (string pattern in patterns)
                    {
                        if (ct.IsCancellationRequested) break;
                        Log(string.Format("Đang chạy: {0}", pattern));

                        string currentPattern = pattern;
                        int currentPass = pass;
                        _activePass = currentPass;
                        _activePattern = currentPattern;
                        FlightRecorder.UpdateRunState(caseId, actualMB, currentPass, currentPattern, Interlocked.Read(ref _totalErrors));
                        long errorsBefore = Interlocked.Read(ref _totalErrors);
                        Stopwatch patSw = Stopwatch.StartNew();

                        Task[] tasks = new Task[blocks.Count];
                        long sharedAtomicTarget = 0;
                        for (int t = 0; t < blocks.Count; t++)
                        {
                            int tid = t;
                            AllocatedMemoryBlock blk = blocks[tid];
                            bool longSoak = (isUnlimited || totalPasses >= 4 || mode == TestMode.ColdToHotSoak);
                            tasks[t] = Task.Run(() =>
                            {
                                if (currentPattern.StartsWith("Atomic Contention"))
                                {
                                    RunAtomicContention(blk, ref sharedAtomicTarget, tid, ct);
                                }
                                else if (currentPattern.StartsWith("iGPU Shared-VRAM"))
                                {
                                    if (tid == 0)
                                    {
                                        int gpuMB = (int)Math.Min(32UL, Math.Max(8UL, actualMB / 64UL));
                                        int gpuBursts = longSoak ? 6 : 3;
                                        var gres = GpuSharedRamStressor.RunSharedRamDmaPass(gpuMB, (ulong)(pass * 97 + 13), gpuBursts, (va, exp, act) =>
                                        {
                                            RecordError(currentPattern + " [" + GpuSharedRamStressor.Probe().GpuName + "]", null, va, exp, act);
                                        }, ct);
                                        LastGpuStress = gres;
                                        Interlocked.Add(ref _bytesProcessed, gres.BytesTransferred);
                                    }
                                    else
                                    {
                                        // Concurrent CPU IMC saturation alongside iGPU DMA bursts!
                                        RunPatternOnBlock(blk, "AVX2 VMOVNTDQ Saturation (IMC)", (ulong)(pass * 131 + tid * 17), longSoak, ct);
                                    }
                                }
                                else
                                {
                                    RunPatternOnBlock(blk, currentPattern, (ulong)(pass * 131 + tid * 17), longSoak, ct);
                                }
                            }, ct);
                        }

                        Task allTasks = Task.WhenAll(tasks);
                        while (!allTasks.IsCompleted)
                        {
                            double secs = Math.Max(0.1, sw.Elapsed.TotalSeconds);
                            long bytesNow = Interlocked.Read(ref _bytesProcessed);
                            double speed = (bytesNow / (1024.0 * 1024.0)) / secs;
                            double pct = isUnlimited
                                ? (((completedSteps % patterns.Count) + 0.5) * 100.0 / patterns.Count)
                                : Math.Min(99.9, ((completedSteps + 0.5) / totalSteps) * 100.0);

                            var h = OnProgress;
                            if (h != null)
                            {
                                h(new TestProgressSnapshot
                                {
                                    CurrentPass = currentPass,
                                    TotalPasses = isUnlimited ? 0 : totalPasses,
                                    CurrentPattern = currentPattern,
                                    ProgressPercent = pct,
                                    SpeedMBps = speed,
                                    Elapsed = sw.Elapsed,
                                    TotalErrors = Interlocked.Read(ref _totalErrors),
                                    BytesProcessed = bytesNow,
                                    UsingAwePhysical = LastRunUsedAwe,
                                    UsingNativeCacheBypass = NativeMemoryOps.IsNativeAvailable
                                });
                            }

                            try { await Task.Delay(250, ct); }
                            catch (OperationCanceledException) { break; }
                        }

                        try { await allTasks; }
                        catch (OperationCanceledException) { break; }

                        patSw.Stop();
                        long errorsAfter = Interlocked.Read(ref _totalErrors);
                        _patternResults.Add(new PatternRunResult
                        {
                            PassNumber = currentPass,
                            PatternName = currentPattern,
                            DurationSeconds = patSw.Elapsed.TotalSeconds,
                            ErrorsFound = errorsAfter - errorsBefore
                        });

                        completedSteps++;
                        double secsDone = Math.Max(0.1, sw.Elapsed.TotalSeconds);
                        long bytesDone = Interlocked.Read(ref _bytesProcessed);
                        LastAverageSpeedMBps = (bytesDone / (1024.0 * 1024.0)) / secsDone;
                        var hDone = OnProgress;
                        if (hDone != null)
                        {
                            hDone(new TestProgressSnapshot
                            {
                                CurrentPass = currentPass,
                                TotalPasses = isUnlimited ? 0 : totalPasses,
                                CurrentPattern = currentPattern,
                                ProgressPercent = isUnlimited ? (((completedSteps % patterns.Count) == 0 ? patterns.Count : (completedSteps % patterns.Count)) * 100.0 / patterns.Count) : (completedSteps * 100.0) / totalSteps,
                                SpeedMBps = LastAverageSpeedMBps,
                                Elapsed = sw.Elapsed,
                                TotalErrors = Interlocked.Read(ref _totalErrors),
                                BytesProcessed = bytesDone,
                                UsingAwePhysical = LastRunUsedAwe,
                                UsingNativeCacheBypass = NativeMemoryOps.IsNativeAvailable
                            });
                        }

                        if (EarlyStopErrorLimit > 0 && Interlocked.Read(ref _totalErrors) >= EarlyStopErrorLimit)
                        {
                            Log(string.Format("[Tự dừng thông minh] Đã thu đủ {0} mẫu lỗi (ngưỡng dừng sớm {1}) — chuyển thẳng sang bước kết luận sửa chữa!", Interlocked.Read(ref _totalErrors), EarlyStopErrorLimit));
                            break;
                        }
                    }
                    if (EarlyStopErrorLimit > 0 && Interlocked.Read(ref _totalErrors) >= EarlyStopErrorLimit)
                        break;
                }

                sw.Stop();
                long finalErrs = Interlocked.Read(ref _totalErrors);
                if (!ct.IsCancellationRequested && EnableSoundAlerts && finalErrs == 0 && !isUnlimited)
                {
                    Task.Run(() => { try { Console.Beep(1046, 120); Console.Beep(1318, 180); } catch { } });
                }
                Log(ct.IsCancellationRequested
                    ? "Bài test đã dừng theo yêu cầu."
                    : string.Format("Hoàn thành trong {0:hh\\:mm\\:ss}. Tổng số lỗi: {1}.", sw.Elapsed, finalErrs));

                return !ct.IsCancellationRequested;
            }
            finally
            {
                FlightRecorder.MarkCleanExit();
                foreach (var blk in blocks) blk.Dispose();
            }
        }

        private unsafe void RunAtomicContention(AllocatedMemoryBlock blk, ref long sharedCounter, int tid, CancellationToken ct)
        {
            // Multi-core LOCK XADD + LOCK CMPXCHG on shared cache line + local 64B false-sharing line
            long* localLine = (long*)blk.BaseAddress.ToPointer();
            int slot = tid & 7; // 8 adjacent 8-byte slots inside the SAME 64-byte cache line
            localLine[slot] = 0;
            const int iters = 1500000;
            long expectedLocal = 0;

            for (int i = 0; i < iters; i++)
            {
                if ((i & 0x3FFFF) == 0 && ct.IsCancellationRequested) return;
                Interlocked.Add(ref sharedCounter, 1L);
                long prev = localLine[slot];
                long next = prev + 3L;
                if (Interlocked.CompareExchange(ref localLine[slot], next, prev) != prev)
                {
                    RecordError("Atomic Contention & False Sharing", blk, (ulong)(localLine + slot), (ulong)prev, (ulong)localLine[slot]);
                }
                expectedLocal += 3L;
            }
            Interlocked.Add(ref _bytesProcessed, (long)iters * 16L);
            if (localLine[slot] != expectedLocal)
                RecordError("Atomic Contention & False Sharing", blk, (ulong)(localLine + slot), (ulong)expectedLocal, (ulong)localLine[slot]);
        }

        private unsafe void RunPatternOnBlock(AllocatedMemoryBlock blk, string pattern, ulong seed, bool longSoak, CancellationToken ct)
        {
            ulong* ptr = (ulong*)blk.BaseAddress.ToPointer();
            ulong byteLength = blk.ByteLength;
            ulong count = byteLength / 8UL;
            const ulong reportStride = 1024UL * 1024UL; // 8 MB in ulongs

            if (pattern.StartsWith("Solid Bits"))
            {
                TestConstantNt(blk, ptr, count, 0x0000000000000000UL, pattern, ct, reportStride);
                if (!ct.IsCancellationRequested) TestConstantNt(blk, ptr, count, 0xFFFFFFFFFFFFFFFFUL, pattern, ct, reportStride);
            }
            else if (pattern.StartsWith("Checkerboard"))
            {
                TestConstantNt(blk, ptr, count, 0x5555555555555555UL, pattern, ct, reportStride);
                if (!ct.IsCancellationRequested) TestConstantNt(blk, ptr, count, 0xAAAAAAAAAAAAAAAAUL, pattern, ct, reportStride);
            }
            else if (pattern.StartsWith("Own Address"))
            {
                ulong salt = 0x9E3779B97F4A7C15UL ^ seed;
                for (ulong i = 0; i < count; i++)
                {
                    if ((i & 0xFFFFFUL) == 0) { if (ct.IsCancellationRequested) return; Interlocked.Add(ref _bytesProcessed, (long)(reportStride * 8UL)); }
                    ptr[i] = ((ulong)(ptr + i)) ^ salt;
                }
                NativeMemoryOps.FlushCacheRange(blk.BaseAddress, byteLength);
                for (ulong i = 0; i < count; i++)
                {
                    if ((i & 0xFFFFFUL) == 0) { if (ct.IsCancellationRequested) return; Interlocked.Add(ref _bytesProcessed, (long)(reportStride * 8UL)); }
                    ulong expected = ((ulong)(ptr + i)) ^ salt;
                    ulong actual = ptr[i];
                    if (actual != expected) RecordError(pattern, blk, (ulong)(ptr + i), expected, actual);
                }
            }
            else if (pattern.StartsWith("March C-"))
            {
                const ulong z = 0x0000000000000000UL;
                const ulong o = 0xFFFFFFFFFFFFFFFFUL;
                NativeMemoryOps.NonTemporalFill64(blk.BaseAddress, count, z);
                Interlocked.Add(ref _bytesProcessed, (long)byteLength);
                if (ct.IsCancellationRequested) return;

                for (ulong i = 0; i < count; i++)
                {
                    if ((i & 0xFFFFFUL) == 0) { if (ct.IsCancellationRequested) return; Interlocked.Add(ref _bytesProcessed, (long)(reportStride * 8UL)); }
                    ulong v = ptr[i]; if (v != z) RecordError(pattern, blk, (ulong)(ptr + i), z, v);
                    ptr[i] = o;
                }
                NativeMemoryOps.FlushCacheRange(blk.BaseAddress, byteLength);

                for (ulong i = 0; i < count; i++)
                {
                    if ((i & 0xFFFFFUL) == 0) { if (ct.IsCancellationRequested) return; Interlocked.Add(ref _bytesProcessed, (long)(reportStride * 8UL)); }
                    ulong v = ptr[i]; if (v != o) RecordError(pattern, blk, (ulong)(ptr + i), o, v);
                    ptr[i] = z;
                }
                NativeMemoryOps.FlushCacheRange(blk.BaseAddress, byteLength);

                for (long i = (long)count - 1; i >= 0; i--)
                {
                    if ((i & 0xFFFFF) == 0) { if (ct.IsCancellationRequested) return; Interlocked.Add(ref _bytesProcessed, (long)(reportStride * 8UL)); }
                    ulong v = ptr[i]; if (v != z) RecordError(pattern, blk, (ulong)(ptr + i), z, v);
                    ptr[i] = o;
                }
                NativeMemoryOps.FlushCacheRange(blk.BaseAddress, byteLength);

                for (long i = (long)count - 1; i >= 0; i--)
                {
                    if ((i & 0xFFFFF) == 0) { if (ct.IsCancellationRequested) return; Interlocked.Add(ref _bytesProcessed, (long)(reportStride * 8UL)); }
                    ulong v = ptr[i]; if (v != o) RecordError(pattern, blk, (ulong)(ptr + i), o, v);
                    ptr[i] = z;
                }
                NativeMemoryOps.FlushCacheRange(blk.BaseAddress, byteLength);

                for (ulong i = 0; i < count; i++)
                {
                    if ((i & 0xFFFFFUL) == 0) { if (ct.IsCancellationRequested) return; Interlocked.Add(ref _bytesProcessed, (long)(reportStride * 8UL)); }
                    ulong v = ptr[i]; if (v != z) RecordError(pattern, blk, (ulong)(ptr + i), z, v);
                }
            }
            else if (pattern.StartsWith("March SS"))
            {
                // 22N Simple Static (RDF + DRDF): w0; ↑(r0,r0,w0,r0,w1); ↑(r1,r1,w1,r1,w0); ↓(r0,r0,w0,r0,w1); ↓(r1,r1,w1,r1,w0); ↑(r0)
                const ulong z = 0x0000000000000000UL, o = 0xFFFFFFFFFFFFFFFFUL;
                NativeMemoryOps.NonTemporalFill64(blk.BaseAddress, count, z);
                NativeMemoryOps.FlushCacheRange(blk.BaseAddress, byteLength);

                for (ulong i = 0; i < count; i++)
                {
                    if ((i & 0xFFFFFUL) == 0) { if (ct.IsCancellationRequested) return; Interlocked.Add(ref _bytesProcessed, (long)(reportStride * 8UL)); }
                    ulong v1 = ptr[i]; if (v1 != z) RecordError(pattern, blk, (ulong)(ptr + i), z, v1);
                    ulong v2 = ptr[i]; if (v2 != z) RecordError(pattern, blk, (ulong)(ptr + i), z, v2);
                    ptr[i] = z;
                    ulong v3 = ptr[i]; if (v3 != z) RecordError(pattern, blk, (ulong)(ptr + i), z, v3);
                    ptr[i] = o;
                }
                NativeMemoryOps.FlushCacheRange(blk.BaseAddress, byteLength);

                for (ulong i = 0; i < count; i++)
                {
                    if ((i & 0xFFFFFUL) == 0) { if (ct.IsCancellationRequested) return; Interlocked.Add(ref _bytesProcessed, (long)(reportStride * 8UL)); }
                    ulong v1 = ptr[i]; if (v1 != o) RecordError(pattern, blk, (ulong)(ptr + i), o, v1);
                    ulong v2 = ptr[i]; if (v2 != o) RecordError(pattern, blk, (ulong)(ptr + i), o, v2);
                    ptr[i] = o;
                    ulong v3 = ptr[i]; if (v3 != o) RecordError(pattern, blk, (ulong)(ptr + i), o, v3);
                    ptr[i] = z;
                }
                NativeMemoryOps.FlushCacheRange(blk.BaseAddress, byteLength);

                for (long i = (long)count - 1; i >= 0; i--)
                {
                    if ((i & 0xFFFFF) == 0) { if (ct.IsCancellationRequested) return; Interlocked.Add(ref _bytesProcessed, (long)(reportStride * 8UL)); }
                    ulong v1 = ptr[i]; if (v1 != z) RecordError(pattern, blk, (ulong)(ptr + i), z, v1);
                    ulong v2 = ptr[i]; if (v2 != z) RecordError(pattern, blk, (ulong)(ptr + i), z, v2);
                    ptr[i] = z;
                    ulong v3 = ptr[i]; if (v3 != z) RecordError(pattern, blk, (ulong)(ptr + i), z, v3);
                    ptr[i] = o;
                }
                NativeMemoryOps.FlushCacheRange(blk.BaseAddress, byteLength);

                for (long i = (long)count - 1; i >= 0; i--)
                {
                    if ((i & 0xFFFFF) == 0) { if (ct.IsCancellationRequested) return; Interlocked.Add(ref _bytesProcessed, (long)(reportStride * 8UL)); }
                    ulong v1 = ptr[i]; if (v1 != o) RecordError(pattern, blk, (ulong)(ptr + i), o, v1);
                    ulong v2 = ptr[i]; if (v2 != o) RecordError(pattern, blk, (ulong)(ptr + i), o, v2);
                    ptr[i] = o;
                    ulong v3 = ptr[i]; if (v3 != o) RecordError(pattern, blk, (ulong)(ptr + i), o, v3);
                    ptr[i] = z;
                }
                NativeMemoryOps.FlushCacheRange(blk.BaseAddress, byteLength);

                for (ulong i = 0; i < count; i++)
                {
                    if ((i & 0xFFFFFUL) == 0) { if (ct.IsCancellationRequested) return; Interlocked.Add(ref _bytesProcessed, (long)(reportStride * 8UL)); }
                    ulong v = ptr[i]; if (v != z) RecordError(pattern, blk, (ulong)(ptr + i), z, v);
                }
            }
            else if (pattern.StartsWith("March LR"))
            {
                // 14N Realistic Linked: w0; ↓(r0,w1); ↑(r1,w0,r0,w1); ↑(r1,w0); ↑(r0,w1,r1,w0); ↑(r0)
                const ulong z = 0x0000000000000000UL, o = 0xFFFFFFFFFFFFFFFFUL;
                NativeMemoryOps.NonTemporalFill64(blk.BaseAddress, count, z);
                NativeMemoryOps.FlushCacheRange(blk.BaseAddress, byteLength);

                for (long i = (long)count - 1; i >= 0; i--)
                {
                    if ((i & 0xFFFFF) == 0) { if (ct.IsCancellationRequested) return; Interlocked.Add(ref _bytesProcessed, (long)(reportStride * 8UL)); }
                    ulong v = ptr[i]; if (v != z) RecordError(pattern, blk, (ulong)(ptr + i), z, v);
                    ptr[i] = o;
                }
                NativeMemoryOps.FlushCacheRange(blk.BaseAddress, byteLength);

                for (ulong i = 0; i < count; i++)
                {
                    if ((i & 0xFFFFFUL) == 0) { if (ct.IsCancellationRequested) return; Interlocked.Add(ref _bytesProcessed, (long)(reportStride * 8UL)); }
                    ulong v1 = ptr[i]; if (v1 != o) RecordError(pattern, blk, (ulong)(ptr + i), o, v1);
                    ptr[i] = z;
                    ulong v2 = ptr[i]; if (v2 != z) RecordError(pattern, blk, (ulong)(ptr + i), z, v2);
                    ptr[i] = o;
                }
                NativeMemoryOps.FlushCacheRange(blk.BaseAddress, byteLength);

                for (ulong i = 0; i < count; i++)
                {
                    if ((i & 0xFFFFFUL) == 0) { if (ct.IsCancellationRequested) return; Interlocked.Add(ref _bytesProcessed, (long)(reportStride * 8UL)); }
                    ulong v = ptr[i]; if (v != o) RecordError(pattern, blk, (ulong)(ptr + i), o, v);
                    ptr[i] = z;
                }
                NativeMemoryOps.FlushCacheRange(blk.BaseAddress, byteLength);

                for (ulong i = 0; i < count; i++)
                {
                    if ((i & 0xFFFFFUL) == 0) { if (ct.IsCancellationRequested) return; Interlocked.Add(ref _bytesProcessed, (long)(reportStride * 8UL)); }
                    ulong v1 = ptr[i]; if (v1 != z) RecordError(pattern, blk, (ulong)(ptr + i), z, v1);
                    ptr[i] = o;
                    ulong v2 = ptr[i]; if (v2 != o) RecordError(pattern, blk, (ulong)(ptr + i), o, v2);
                    ptr[i] = z;
                }
                NativeMemoryOps.FlushCacheRange(blk.BaseAddress, byteLength);

                for (ulong i = 0; i < count; i++)
                {
                    if ((i & 0xFFFFFUL) == 0) { if (ct.IsCancellationRequested) return; Interlocked.Add(ref _bytesProcessed, (long)(reportStride * 8UL)); }
                    ulong v = ptr[i]; if (v != z) RecordError(pattern, blk, (ulong)(ptr + i), z, v);
                }
            }
            else if (pattern.StartsWith("March RAW"))
            {
                // 26N Dynamic Read-After-Write: w0; ↑(r0,w0,r0,r0,w1,r1); ↑(r1,w1,r1,r1,w0,r0); ↓(r0,w0,r0,r0,w1,r1); ↓(r1,w1,r1,r1,w0,r0); ↑(r0)
                const ulong z = 0x0000000000000000UL, o = 0xFFFFFFFFFFFFFFFFUL;
                NativeMemoryOps.NonTemporalFill64(blk.BaseAddress, count, z);
                NativeMemoryOps.FlushCacheRange(blk.BaseAddress, byteLength);

                for (ulong i = 0; i < count; i++)
                {
                    if ((i & 0xFFFFFUL) == 0) { if (ct.IsCancellationRequested) return; Interlocked.Add(ref _bytesProcessed, (long)(reportStride * 8UL)); }
                    ulong v = ptr[i]; if (v != z) RecordError(pattern, blk, (ulong)(ptr + i), z, v);
                    ptr[i] = z;
                    v = ptr[i]; if (v != z) RecordError(pattern, blk, (ulong)(ptr + i), z, v);
                    v = ptr[i]; if (v != z) RecordError(pattern, blk, (ulong)(ptr + i), z, v);
                    ptr[i] = o;
                    v = ptr[i]; if (v != o) RecordError(pattern, blk, (ulong)(ptr + i), o, v);
                }
                NativeMemoryOps.FlushCacheRange(blk.BaseAddress, byteLength);

                for (ulong i = 0; i < count; i++)
                {
                    if ((i & 0xFFFFFUL) == 0) { if (ct.IsCancellationRequested) return; Interlocked.Add(ref _bytesProcessed, (long)(reportStride * 8UL)); }
                    ulong v = ptr[i]; if (v != o) RecordError(pattern, blk, (ulong)(ptr + i), o, v);
                    ptr[i] = o;
                    v = ptr[i]; if (v != o) RecordError(pattern, blk, (ulong)(ptr + i), o, v);
                    v = ptr[i]; if (v != o) RecordError(pattern, blk, (ulong)(ptr + i), o, v);
                    ptr[i] = z;
                    v = ptr[i]; if (v != z) RecordError(pattern, blk, (ulong)(ptr + i), z, v);
                }
                NativeMemoryOps.FlushCacheRange(blk.BaseAddress, byteLength);

                for (long i = (long)count - 1; i >= 0; i--)
                {
                    if ((i & 0xFFFFF) == 0) { if (ct.IsCancellationRequested) return; Interlocked.Add(ref _bytesProcessed, (long)(reportStride * 8UL)); }
                    ulong v = ptr[i]; if (v != z) RecordError(pattern, blk, (ulong)(ptr + i), z, v);
                    ptr[i] = z;
                    v = ptr[i]; if (v != z) RecordError(pattern, blk, (ulong)(ptr + i), z, v);
                    v = ptr[i]; if (v != z) RecordError(pattern, blk, (ulong)(ptr + i), z, v);
                    ptr[i] = o;
                    v = ptr[i]; if (v != o) RecordError(pattern, blk, (ulong)(ptr + i), o, v);
                }
                NativeMemoryOps.FlushCacheRange(blk.BaseAddress, byteLength);

                for (long i = (long)count - 1; i >= 0; i--)
                {
                    if ((i & 0xFFFFF) == 0) { if (ct.IsCancellationRequested) return; Interlocked.Add(ref _bytesProcessed, (long)(reportStride * 8UL)); }
                    ulong v = ptr[i]; if (v != o) RecordError(pattern, blk, (ulong)(ptr + i), o, v);
                    ptr[i] = o;
                    v = ptr[i]; if (v != o) RecordError(pattern, blk, (ulong)(ptr + i), o, v);
                    v = ptr[i]; if (v != o) RecordError(pattern, blk, (ulong)(ptr + i), o, v);
                    ptr[i] = z;
                    v = ptr[i]; if (v != z) RecordError(pattern, blk, (ulong)(ptr + i), z, v);
                }
                NativeMemoryOps.FlushCacheRange(blk.BaseAddress, byteLength);

                for (ulong i = 0; i < count; i++)
                {
                    if ((i & 0xFFFFFUL) == 0) { if (ct.IsCancellationRequested) return; Interlocked.Add(ref _bytesProcessed, (long)(reportStride * 8UL)); }
                    ulong v = ptr[i]; if (v != z) RecordError(pattern, blk, (ulong)(ptr + i), z, v);
                }
            }
            else if (pattern.StartsWith("GALPAT"))
            {
                // Sliding-window Galloping Pattern (Sense Amplifier Recovery & Address Decoder delay)
                const ulong winWords = 128UL; // 1 KB window -> 128*128 checks per window
                int windows = (int)Math.Min(48UL, count / winWords);
                ulong step = windows > 0 ? (count / (ulong)windows) : winWords;
                if (step < winWords) step = winWords;

                for (int w = 0; w < windows && !ct.IsCancellationRequested; w++)
                {
                    ulong baseIdx = (ulong)w * step;
                    if (baseIdx + winWords > count) break;
                    for (ulong i = 0; i < winWords; i++) ptr[baseIdx + i] = 0UL;
                    NativeMemoryOps.FlushCacheRange(IntPtr.Add(blk.BaseAddress, (int)(baseIdx * 8UL)), winWords * 8UL);

                    for (ulong t = 0; t < winWords && !ct.IsCancellationRequested; t++)
                    {
                        ptr[baseIdx + t] = 0xFFFFFFFFFFFFFFFFUL;
                        for (ulong j = 0; j < winWords; j++)
                        {
                            if (j == t) continue;
                            ulong bg = ptr[baseIdx + j];
                            if (bg != 0UL) RecordError(pattern, blk, (ulong)(ptr + baseIdx + j), 0UL, bg);
                            ulong tg = ptr[baseIdx + t];
                            if (tg != 0xFFFFFFFFFFFFFFFFUL) RecordError(pattern, blk, (ulong)(ptr + baseIdx + t), 0xFFFFFFFFFFFFFFFFUL, tg);
                        }
                        ptr[baseIdx + t] = 0UL;
                    }
                    Interlocked.Add(ref _bytesProcessed, (long)(winWords * winWords * 16UL));
                }
            }
            else if (pattern.StartsWith("Row-Miss"))
            {
                // 8KB & 16KB Strided Access to force DRAM Row-Miss / Bank Thrashing (tRCD/tRP/tRAS/tRRD/tFAW)
                ulong[] strides = { 1024UL, 2048UL }; // 8 KB and 16 KB in 64-bit words
                foreach (ulong stride in strides)
                {
                    if (ct.IsCancellationRequested) return;
                    ulong patA = 0xA55AA55AA55AA55AUL ^ seed ^ stride;
                    for (ulong offset = 0; offset < stride && !ct.IsCancellationRequested; offset += 8)
                    {
                        for (ulong i = offset; i < count; i += stride)
                            ptr[i] = patA ^ i;
                    }
                    NativeMemoryOps.FlushCacheRange(blk.BaseAddress, byteLength);
                    for (ulong offset = 0; offset < stride && !ct.IsCancellationRequested; offset += 8)
                    {
                        for (ulong i = offset; i < count; i += stride)
                        {
                            ulong exp = patA ^ i;
                            ulong act = ptr[i];
                            if (act != exp) RecordError(pattern, blk, (ulong)(ptr + i), exp, act);
                        }
                    }
                    Interlocked.Add(ref _bytesProcessed, (long)(byteLength / 4UL));
                }
            }
            else if (pattern.StartsWith("Many-Sided Rowhammer"))
            {
                // 8-Aggressor Many-Sided + Half-Double Rowhammer (native HammerManyRows TRR bypass)
                const ulong victimPattern = 0x5555555555555555UL;
                NativeMemoryOps.NonTemporalFill64(blk.BaseAddress, count, victimPattern);
                NativeMemoryOps.FlushCacheRange(blk.BaseAddress, byteLength);

                ulong rowStep = 64UL * 1024UL; // 64 KB spacing (Half-Double + Bank rows)
                int groups = (int)Math.Min(16UL, byteLength / (rowStep * 16UL));
                if (groups < 1) groups = 1;

                IntPtr[] agg8 = new IntPtr[8];
                for (int g = 0; g < groups && !ct.IsCancellationRequested; g++)
                {
                    ulong groupBase = (ulong)g * rowStep * 16UL;
                    int validAgg = 0;
                    for (int a = 0; a < 8; a++)
                    {
                        ulong off = groupBase + (ulong)(a * 2) * rowStep;
                        if (off + 64UL < byteLength)
                        {
                            agg8[validAgg++] = IntPtr.Add(blk.BaseAddress, (int)off);
                        }
                    }
                    if (validAgg == 8)
                        NativeMemoryOps.HammerManyRows(agg8, 35000UL);
                    else if (validAgg >= 2)
                        NativeMemoryOps.HammerRowPair(agg8[0], agg8[1], 45000UL);
                    Interlocked.Add(ref _bytesProcessed, (long)(rowStep * 8UL));
                }

                NativeMemoryOps.FlushCacheRange(blk.BaseAddress, byteLength);
                for (ulong i = 0; i < count; i++)
                {
                    if ((i & 0xFFFFFUL) == 0) { if (ct.IsCancellationRequested) return; Interlocked.Add(ref _bytesProcessed, (long)(reportStride * 8UL)); }
                    ulong actual = ptr[i];
                    if (actual != victimPattern) RecordError(pattern, blk, (ulong)(ptr + i), victimPattern, actual);
                }
            }
            else if (pattern.StartsWith("SSO / SSN"))
            {
                // Simultaneous Switching Noise: rapid full-bus 0x0000... <-> 0xFFFF... via AVX2 VMOVNTDQ for Vdroop
                for (int burst = 0; burst < 4 && !ct.IsCancellationRequested; burst++)
                {
                    ulong p = (burst % 2 == 0) ? 0x0000000000000000UL : 0xFFFFFFFFFFFFFFFFUL;
                    NativeMemoryOps.NonTemporalFill64(blk.BaseAddress, count, p);
                    Interlocked.Add(ref _bytesProcessed, (long)byteLength);
                }
                // Alternating 64-byte cache-line 0x00 / 0xFF checkerboard for peak bus di/dt
                for (ulong i = 0; i < count; i++)
                {
                    if ((i & 0xFFFFFUL) == 0) { if (ct.IsCancellationRequested) return; Interlocked.Add(ref _bytesProcessed, (long)(reportStride * 8UL)); }
                    ptr[i] = ((i & 1UL) == 0) ? 0x0000000000000000UL : 0xFFFFFFFFFFFFFFFFUL;
                }
                NativeMemoryOps.FlushCacheRange(blk.BaseAddress, byteLength);
                for (ulong i = 0; i < count; i++)
                {
                    if ((i & 0xFFFFFUL) == 0) { if (ct.IsCancellationRequested) return; Interlocked.Add(ref _bytesProcessed, (long)(reportStride * 8UL)); }
                    ulong exp = ((i & 1UL) == 0) ? 0x0000000000000000UL : 0xFFFFFFFFFFFFFFFFUL;
                    ulong act = ptr[i];
                    if (act != exp) RecordError(pattern, blk, (ulong)(ptr + i), exp, act);
                }
            }
            else if (pattern.StartsWith("PRBS31"))
            {
                // PRBS31 LFSR (x^31 + x^28 + 1) + Victim-Aggressor Crosstalk/ISI across all 8 bit positions per byte
                uint lfsr = (uint)((0x5A3C96E1UL ^ seed) & 0x7FFFFFFFUL);
                if (lfsr == 0) lfsr = 1;
                ulong victimBit = seed & 7UL;
                ulong victimMask = 0x0101010101010101UL << (int)victimBit;
                ulong victimVal = ((seed & 8UL) != 0) ? victimMask : 0UL; // hold victim bit constant 0 or 1

                uint s0 = lfsr;
                for (ulong i = 0; i < count; i++)
                {
                    if ((i & 0xFFFFFUL) == 0) { if (ct.IsCancellationRequested) return; Interlocked.Add(ref _bytesProcessed, (long)(reportStride * 8UL)); }
                    uint bit1 = ((lfsr >> 30) ^ (lfsr >> 27)) & 1U;
                    lfsr = ((lfsr << 1) | bit1) & 0x7FFFFFFFU;
                    uint bit2 = ((lfsr >> 30) ^ (lfsr >> 27)) & 1U;
                    lfsr = ((lfsr << 1) | bit2) & 0x7FFFFFFFU;
                    ulong agg = (((ulong)lfsr) << 33) | ((ulong)lfsr << 2) ^ (i * 0x0101010101010101UL);
                    ptr[i] = (agg & ~victimMask) | victimVal;
                }
                NativeMemoryOps.FlushCacheRange(blk.BaseAddress, byteLength);
                lfsr = s0;
                for (ulong i = 0; i < count; i++)
                {
                    if ((i & 0xFFFFFUL) == 0) { if (ct.IsCancellationRequested) return; Interlocked.Add(ref _bytesProcessed, (long)(reportStride * 8UL)); }
                    uint bit1 = ((lfsr >> 30) ^ (lfsr >> 27)) & 1U;
                    lfsr = ((lfsr << 1) | bit1) & 0x7FFFFFFFU;
                    uint bit2 = ((lfsr >> 30) ^ (lfsr >> 27)) & 1U;
                    lfsr = ((lfsr << 1) | bit2) & 0x7FFFFFFFU;
                    ulong agg = (((ulong)lfsr) << 33) | ((ulong)lfsr << 2) ^ (i * 0x0101010101010101UL);
                    ulong exp = (agg & ~victimMask) | victimVal;
                    ulong act = ptr[i];
                    if (act != exp) RecordError(pattern, blk, (ulong)(ptr + i), exp, act);
                }
            }
            else if (pattern.StartsWith("AVX2 VMOVNTDQ"))
            {
                // Multi-pattern 256-bit Non-Temporal Saturation across all threads for peak IMC / VSOC / VCCSA load
                ulong[] pats = { 0xA5A5A5A5A5A5A5A5UL, 0x5A5A5A5A5A5A5A5AUL, 0x3C3C3C3C3C3C3C3CUL, 0xC3C3C3C3C3C3C3C3UL };
                foreach (ulong p in pats)
                {
                    if (ct.IsCancellationRequested) return;
                    NativeMemoryOps.NonTemporalFill64(blk.BaseAddress, count, p);
                    Interlocked.Add(ref _bytesProcessed, (long)byteLength);
                }
                ulong finalP = pats[3];
                NativeMemoryOps.FlushCacheRange(blk.BaseAddress, byteLength);
                for (ulong i = 0; i < count; i++)
                {
                    if ((i & 0xFFFFFUL) == 0) { if (ct.IsCancellationRequested) return; Interlocked.Add(ref _bytesProcessed, (long)(reportStride * 8UL)); }
                    ulong act = ptr[i];
                    if (act != finalP) RecordError(pattern, blk, (ulong)(ptr + i), finalP, act);
                }
            }
            else if (pattern.StartsWith("Mirror Move"))
            {
                // TM5 Anta777-style Inverted Mirror Move + Far-Stride Random Block Copy
                ulong half = count / 2UL;
                ulong salt = 0x517CC1B727220A95UL ^ seed;
                for (ulong i = 0; i < half; i++)
                {
                    if ((i & 0xFFFFFUL) == 0) { if (ct.IsCancellationRequested) return; Interlocked.Add(ref _bytesProcessed, (long)(reportStride * 8UL)); }
                    ptr[i] = (i * 0x9E3779B97F4A7C15UL) ^ salt;
                }
                // Inverted reverse mirror into upper half
                for (ulong i = 0; i < half; i++)
                {
                    if ((i & 0xFFFFFUL) == 0) { if (ct.IsCancellationRequested) return; Interlocked.Add(ref _bytesProcessed, (long)(reportStride * 8UL)); }
                    ptr[count - 1UL - i] = ~ptr[i];
                }
                NativeMemoryOps.FlushCacheRange(blk.BaseAddress, byteLength);
                for (ulong i = 0; i < half; i++)
                {
                    if ((i & 0xFFFFFUL) == 0) { if (ct.IsCancellationRequested) return; Interlocked.Add(ref _bytesProcessed, (long)(reportStride * 8UL)); }
                    ulong expLo = (i * 0x9E3779B97F4A7C15UL) ^ salt;
                    ulong expHi = ~expLo;
                    ulong actHi = ptr[count - 1UL - i];
                    if (actHi != expHi) RecordError(pattern, blk, (ulong)(ptr + count - 1UL - i), expHi, actHi);
                }
            }
            else if (pattern.StartsWith("FFT / VT3"))
            {
                // y-cruncher VT3 style: in-place Radix-2 Cooley-Tukey Forward + Inverse FFT over RAM > L3 cache
                // Each complex sample = 2 doubles (16 bytes). Choose power-of-2 N fitting inside buffer (up to 524288 = 8 MB/thread -> 128 MB across 16T!)
                int n = 65536;
                while ((ulong)(n * 2 * 16) <= byteLength && n < 524288) n <<= 1;
                double* re = (double*)blk.BaseAddress.ToPointer();
                double* im = re + n;

                for (int i = 0; i < n; i++)
                {
                    re[i] = Math.Sin((i & 255) * 0.12345 + (seed & 15)) + Math.Cos((i & 1023) * 0.0173);
                    im[i] = Math.Cos((i & 127) * 0.23456);
                }
                // Forward FFT
                RunRadix2Fft(re, im, n, false, ct);
                if (ct.IsCancellationRequested) return;
                NativeMemoryOps.FlushCacheRange(blk.BaseAddress, (ulong)(n * 16));
                // Inverse FFT
                RunRadix2Fft(re, im, n, true, ct);
                if (ct.IsCancellationRequested) return;
                Interlocked.Add(ref _bytesProcessed, (long)(n * 16L * 18L));

                // Verify round-trip RAM -> IMC -> Cache -> FPU -> RAM accuracy
                for (int i = 0; i < n; i++)
                {
                    double expRe = Math.Sin((i & 255) * 0.12345 + (seed & 15)) + Math.Cos((i & 1023) * 0.0173);
                    double expIm = Math.Cos((i & 127) * 0.23456);
                    if (Math.Abs(re[i] - expRe) > 1e-6 || double.IsNaN(re[i]))
                        RecordError(pattern, blk, (ulong)(re + i), (ulong)BitConverter.DoubleToInt64Bits(expRe), (ulong)BitConverter.DoubleToInt64Bits(re[i]));
                    if (Math.Abs(im[i] - expIm) > 1e-6 || double.IsNaN(im[i]))
                        RecordError(pattern, blk, (ulong)(im + i), (ulong)BitConverter.DoubleToInt64Bits(expIm), (ulong)BitConverter.DoubleToInt64Bits(im[i]));
                }
            }
            else if (pattern.StartsWith("Walking"))
            {
                ulong[] walk = { 0x0101010101010101UL, 0x0202020202020202UL, 0x0404040404040404UL, 0x0808080808080808UL,
                                 0x1010101010101010UL, 0x2020202020202020UL, 0x4040404040404040UL, 0x8080808080808080UL };
                for (ulong i = 0; i < count; i++)
                {
                    if ((i & 0xFFFFFUL) == 0) { if (ct.IsCancellationRequested) return; Interlocked.Add(ref _bytesProcessed, (long)(reportStride * 8UL)); }
                    ptr[i] = walk[i & 7UL];
                }
                NativeMemoryOps.FlushCacheRange(blk.BaseAddress, byteLength);
                for (ulong i = 0; i < count; i++)
                {
                    if ((i & 0xFFFFFUL) == 0) { if (ct.IsCancellationRequested) return; Interlocked.Add(ref _bytesProcessed, (long)(reportStride * 8UL)); }
                    ulong expected = walk[i & 7UL];
                    ulong actual = ptr[i];
                    if (actual != expected) RecordError(pattern, blk, (ulong)(ptr + i), expected, actual);
                }
            }
            else if (pattern.StartsWith("Moving Inversions"))
            {
                ulong p1 = 0x0F0F0F0F0F0F0F0FUL ^ (seed * 0x101010101010101UL);
                ulong p2 = ~p1;
                NativeMemoryOps.NonTemporalFill64(blk.BaseAddress, count, p1);
                Interlocked.Add(ref _bytesProcessed, (long)byteLength);
                for (ulong i = 0; i < count; i++)
                {
                    if ((i & 0xFFFFFUL) == 0) { if (ct.IsCancellationRequested) return; Interlocked.Add(ref _bytesProcessed, (long)(reportStride * 8UL)); }
                    ulong actual = ptr[i];
                    if (actual != p1) RecordError(pattern, blk, (ulong)(ptr + i), p1, actual);
                    ptr[i] = p2;
                }
                NativeMemoryOps.FlushCacheRange(blk.BaseAddress, byteLength);
                for (long i = (long)count - 1; i >= 0; i--)
                {
                    if ((i & 0xFFFFF) == 0) { if (ct.IsCancellationRequested) return; Interlocked.Add(ref _bytesProcessed, (long)(reportStride * 8UL)); }
                    ulong actual = ptr[i];
                    if (actual != p2) RecordError(pattern, blk, (ulong)(ptr + i), p2, actual);
                }
            }
            else if (pattern.StartsWith("Random"))
            {
                ulong x = 0x2545F4914F6CDD1DUL ^ (seed + 1UL);
                for (ulong i = 0; i < count; i++)
                {
                    if ((i & 0xFFFFFUL) == 0) { if (ct.IsCancellationRequested) return; Interlocked.Add(ref _bytesProcessed, (long)(reportStride * 8UL)); }
                    x ^= x >> 12; x ^= x << 25; x ^= x >> 27;
                    ptr[i] = x * 0x2545F4914F6CDD1DUL;
                }
                NativeMemoryOps.FlushCacheRange(blk.BaseAddress, byteLength);
                x = 0x2545F4914F6CDD1DUL ^ (seed + 1UL);
                for (ulong i = 0; i < count; i++)
                {
                    if ((i & 0xFFFFFUL) == 0) { if (ct.IsCancellationRequested) return; Interlocked.Add(ref _bytesProcessed, (long)(reportStride * 8UL)); }
                    x ^= x >> 12; x ^= x << 25; x ^= x >> 27;
                    ulong expected = x * 0x2545F4914F6CDD1DUL;
                    ulong actual = ptr[i];
                    if (actual != expected) RecordError(pattern, blk, (ulong)(ptr + i), expected, actual);
                }
            }
            else if (pattern.StartsWith("Modulo-20"))
            {
                ulong p1 = 0x3C3C3C3C3C3C3C3CUL ^ seed;
                ulong p2 = ~p1;
                for (ulong i = 0; i < count; i += 20)
                {
                    if ((i & 0xFFFFFUL) == 0) { if (ct.IsCancellationRequested) return; Interlocked.Add(ref _bytesProcessed, (long)(reportStride * 8UL)); }
                    ptr[i] = p1;
                }
                for (ulong i = 0; i < count; i++)
                {
                    if ((i & 0xFFFFFUL) == 0) { if (ct.IsCancellationRequested) return; Interlocked.Add(ref _bytesProcessed, (long)(reportStride * 8UL)); }
                    if (i % 20 != 0) ptr[i] = p2;
                }
                NativeMemoryOps.FlushCacheRange(blk.BaseAddress, byteLength);
                for (ulong i = 0; i < count; i += 20)
                {
                    if ((i & 0xFFFFFUL) == 0) { if (ct.IsCancellationRequested) return; Interlocked.Add(ref _bytesProcessed, (long)(reportStride * 8UL)); }
                    ulong actual = ptr[i];
                    if (actual != p1) RecordError(pattern, blk, (ulong)(ptr + i), p1, actual);
                }
            }
            else if (pattern.StartsWith("Thermal-Loaded Bit Fade"))
            {
                // Keep 75% untouched for retention soak while hammering the remaining 25% with AVX2/FPU heat load!
                ulong retCount = (count * 3UL) / 4UL;
                retCount &= ~3UL; // 32-byte aligned
                ulong heatCount = count - retCount;
                ulong fadeVal = ((seed & 1UL) == 0) ? 0xFFFFFFFFFFFFFFFFUL : 0x0000000000000000UL;

                NativeMemoryOps.NonTemporalFill64(blk.BaseAddress, retCount, fadeVal);
                NativeMemoryOps.FlushCacheRange(blk.BaseAddress, retCount * 8UL);
                Interlocked.Add(ref _bytesProcessed, (long)(retCount * 8UL));

                // Thermal soak duration: 4s for fast 1-pass / smoke, 20s per pass during multi-pass / unlimited burn-in
                int soakMs = longSoak ? 20000 : 4000;
                Stopwatch soakSw = Stopwatch.StartNew();
                IntPtr heatPtr = IntPtr.Add(blk.BaseAddress, (int)(retCount * 8UL));
                ulong burnFlip = 0xAAAAAAAAAAAAAAAAUL;
                while (soakSw.ElapsedMilliseconds < soakMs && !ct.IsCancellationRequested)
                {
                    if (heatCount >= 1024)
                    {
                        NativeMemoryOps.NonTemporalFill64(heatPtr, heatCount, burnFlip);
                        burnFlip = ~burnFlip;
                        Interlocked.Add(ref _bytesProcessed, (long)(heatCount * 8UL));
                    }
                    else Thread.Sleep(50);
                }

                NativeMemoryOps.FlushCacheRange(blk.BaseAddress, retCount * 8UL);
                for (ulong i = 0; i < retCount; i++)
                {
                    if ((i & 0xFFFFFUL) == 0) { if (ct.IsCancellationRequested) return; Interlocked.Add(ref _bytesProcessed, (long)(reportStride * 8UL)); }
                    ulong actual = ptr[i];
                    if (actual != fadeVal) RecordError(pattern, blk, (ulong)(ptr + i), fadeVal, actual);
                }
            }
            else // Block Move
            {
                ulong half = count / 2UL;
                ulong baseVal = 0xA5A55A5AF0F00F0FUL ^ seed;
                for (ulong i = 0; i < half; i++)
                {
                    if ((i & 0xFFFFFUL) == 0) { if (ct.IsCancellationRequested) return; Interlocked.Add(ref _bytesProcessed, (long)(reportStride * 8UL)); }
                    ptr[i] = baseVal + i;
                }
                Buffer.MemoryCopy(ptr, ptr + half, half * 8UL, half * 8UL);
                NativeMemoryOps.FlushCacheRange(blk.BaseAddress, byteLength);
                Interlocked.Add(ref _bytesProcessed, (long)(half * 8UL));
                for (ulong i = 0; i < half; i++)
                {
                    if ((i & 0xFFFFFUL) == 0) { if (ct.IsCancellationRequested) return; Interlocked.Add(ref _bytesProcessed, (long)(reportStride * 8UL)); }
                    ulong expected = baseVal + i;
                    ulong actual = ptr[half + i];
                    if (actual != expected) RecordError(pattern, blk, (ulong)(ptr + half + i), expected, actual);
                }
            }
        }

        private unsafe void RunRadix2Fft(double* re, double* im, int n, bool inverse, CancellationToken ct)
        {
            for (int i = 1, j = 0; i < n; i++)
            {
                int bit = n >> 1;
                for (; (j & bit) != 0; bit >>= 1) j ^= bit;
                j ^= bit;
                if (i < j)
                {
                    double tr = re[i]; re[i] = re[j]; re[j] = tr;
                    double ti = im[i]; im[i] = im[j]; im[j] = ti;
                }
            }
            for (int len = 2; len <= n; len <<= 1)
            {
                if (ct.IsCancellationRequested) return;
                double ang = 2.0 * Math.PI / len * (inverse ? -1.0 : 1.0);
                double wlenRe = Math.Cos(ang), wlenIm = Math.Sin(ang);
                int half = len >> 1;
                for (int i = 0; i < n; i += len)
                {
                    double wRe = 1.0, wIm = 0.0;
                    for (int j = 0; j < half; j++)
                    {
                        int u = i + j, v = u + half;
                        double uRe = re[u], uIm = im[u];
                        double vRe = re[v] * wRe - im[v] * wIm;
                        double vIm = re[v] * wIm + im[v] * wRe;
                        re[u] = uRe + vRe; im[u] = uIm + vIm;
                        re[v] = uRe - vRe; im[v] = uIm - vIm;
                        double nwRe = wRe * wlenRe - wIm * wlenIm;
                        wIm = wRe * wlenIm + wIm * wlenRe;
                        wRe = nwRe;
                    }
                }
            }
            if (inverse)
            {
                double invN = 1.0 / n;
                for (int i = 0; i < n; i++) { re[i] *= invN; im[i] *= invN; }
            }
        }

        private unsafe void TestConstantNt(AllocatedMemoryBlock blk, ulong* ptr, ulong count, ulong val, string pattern, CancellationToken ct, ulong reportStride)
        {
            NativeMemoryOps.NonTemporalFill64(blk.BaseAddress, count, val);
            Interlocked.Add(ref _bytesProcessed, (long)(count * 8UL));
            if (ct.IsCancellationRequested) return;
            NativeMemoryOps.FlushCacheRange(blk.BaseAddress, count * 8UL);
            for (ulong i = 0; i < count; i++)
            {
                if ((i & 0xFFFFFUL) == 0) { if (ct.IsCancellationRequested) return; Interlocked.Add(ref _bytesProcessed, (long)(reportStride * 8UL)); }
                ulong actual = ptr[i];
                if (actual != val) RecordError(pattern, blk, (ulong)(ptr + i), val, actual);
            }
        }

        public async Task RunLiveFaultProbeAsync(bool enableGeigerAudio, Action<double, long> onTick, CancellationToken ct)
        {
            await Task.Run(() =>
            {
                const ulong probeBytes = 32UL * 1024UL * 1024UL;
                using (var blk = AweMemoryManager.AllocateBestAvailable(probeBytes, true))
                {
                    if (blk == null) return;
                    unsafe
                    {
                        ulong* ptr = (ulong*)blk.BaseAddress.ToPointer();
                        ulong count = probeBytes / 8UL;
                        ulong totalProbeErrors = 0;
                        Stopwatch sw = Stopwatch.StartNew();

                        while (!ct.IsCancellationRequested)
                        {
                            long tickErrors = 0;
                            ulong pat = 0x55AA55AA55AA55AAUL ^ (ulong)sw.ElapsedMilliseconds;
                            NativeMemoryOps.NonTemporalFill64(blk.BaseAddress, count, pat);
                            NativeMemoryOps.FlushCacheRange(blk.BaseAddress, probeBytes);
                            for (ulong i = 0; i < count && !ct.IsCancellationRequested; i++)
                            {
                                ulong actual = ptr[i];
                                if (actual != pat)
                                {
                                    tickErrors++;
                                    totalProbeErrors++;
                                    RecordError("Dò mặt lỗi (CLFLUSH Probe)", blk, (ulong)(ptr + i), pat, actual);
                                }
                            }
                            double secs = Math.Max(0.15, sw.Elapsed.TotalSeconds);
                            double errPerSec = tickErrors / secs;
                            sw.Restart();

                            if (onTick != null) onTick(errPerSec, (long)totalProbeErrors);

                            if (enableGeigerAudio && tickErrors > 0)
                            {
                                try { Console.Beep(Math.Min(2400, 500 + (int)(errPerSec * 40)), 60); } catch { }
                            }
                            Thread.Sleep(200);
                        }
                    }
                }
            }, ct);
        }

        /// <summary>
        /// Intel MLC / AIDA64-style Pointer-Chasing Latency Ladder from 16 KB (L1) to 128 MB (DRAM).
        /// Uses Sattolo's single-cycle shuffle over 64-byte cache lines to defeat hardware prefetchers.
        /// </summary>
        public async Task<List<LatencyPoint>> RunLatencyLadderAsync(CancellationToken ct)
        {
            return await Task.Run(() =>
            {
                int[] sizesKB = { 16, 64, 256, 1024, 4096, 16384, 65536, 131072 };
                string[] labels = { "16 KB", "64 KB", "256 KB", "1 MB", "4 MB", "16 MB", "64 MB", "128 MB" };
                var results = new List<LatencyPoint>();
                var rng = new Random(1337);

                for (int idx = 0; idx < sizesKB.Length && !ct.IsCancellationRequested; idx++)
                {
                    int bytes = sizesKB[idx] * 1024;
                    int nodes = bytes / 64; // 64-byte cache line stride
                    int[] perm = new int[nodes];
                    for (int i = 0; i < nodes; i++) perm[i] = i;
                    // Sattolo single-cycle permutation
                    for (int i = nodes - 1; i > 0; i--)
                    {
                        int j = rng.Next(i);
                        int tmp = perm[i]; perm[i] = perm[j]; perm[j] = tmp;
                    }

                    int[] nextIdx = new int[nodes];
                    for (int i = 0; i < nodes; i++) nextIdx[perm[i]] = perm[(i + 1) % nodes];

                    using (var blk = AweMemoryManager.AllocateBestAvailable((ulong)bytes, false))
                    {
                        if (blk == null) continue;
                        unsafe
                        {
                            int* basePtr = (int*)blk.BaseAddress.ToPointer();
                            for (int i = 0; i < nodes; i++)
                                basePtr[i * 16] = nextIdx[i] * 16; // store int-offset of next 64B node

                            // Warmup
                            int cur = 0;
                            int warmHops = Math.Min(nodes, 10000);
                            for (int h = 0; h < warmHops; h++) cur = basePtr[cur];

                            int hops = sizesKB[idx] <= 1024 ? 4000000 : (sizesKB[idx] <= 16384 ? 1500000 : 600000);
                            Stopwatch sw = Stopwatch.StartNew();
                            for (int h = 0; h < hops; h += 4)
                            {
                                cur = basePtr[cur];
                                cur = basePtr[cur];
                                cur = basePtr[cur];
                                cur = basePtr[cur];
                            }
                            sw.Stop();
                            if (cur == -999) Log("sink");

                            double ns = (sw.Elapsed.TotalSeconds * 1e9) / hops;
                            string tier = ns < 2.5 ? "L1 Cache" : (ns < 8.0 ? "L2 Cache" : (ns < 32.0 ? "L3 Cache" : "Main DRAM"));
                            results.Add(new LatencyPoint
                            {
                                Label = labels[idx],
                                SizeKB = sizesKB[idx],
                                LatencyNs = ns,
                                TierHint = tier
                            });
                        }
                    }
                }
                return results;
            }, ct);
        }

        public async Task<BenchmarkResult> RunBandwidthBenchmarkAsync(List<RamStickInfo> sticks, CancellationToken ct)
        {
            return await Task.Run(() =>
            {
                const ulong sizeBytes = 256UL * 1024UL * 1024UL;
                var res = new BenchmarkResult();

                if (sticks != null && sticks.Count > 0)
                {
                    int maxSpeed = sticks.Max(s => s.SpeedMHz);
                    int channels = sticks.Count >= 2 ? 2 : 1;
                    res.TheoreticalGBps = (maxSpeed * 8.0 * channels) / 1000.0;
                }

                using (var blkA = AweMemoryManager.AllocateBestAvailable(sizeBytes, false))
                using (var blkB = AweMemoryManager.AllocateBestAvailable(sizeBytes, false))
                {
                    if (blkA == null || blkB == null) return res;
                    unsafe
                    {
                        ulong* pa = (ulong*)blkA.BaseAddress.ToPointer();
                        ulong* pb = (ulong*)blkB.BaseAddress.ToPointer();
                        ulong count = sizeBytes / 8UL;
                        int iters = 6;

                        for (ulong i = 0; i < count; i += 64) { pa[i] = i; pb[i] = i; }

                        // Non-temporal Write
                        Stopwatch sw = Stopwatch.StartNew();
                        for (int k = 0; k < iters && !ct.IsCancellationRequested; k++)
                            NativeMemoryOps.NonTemporalFill64(blkA.BaseAddress, count, 0x55AA55AA55AA55AAUL ^ (ulong)k);
                        sw.Stop();
                        res.WriteGBps = ((sizeBytes * (ulong)iters) / (1024.0 * 1024.0 * 1024.0)) / Math.Max(0.001, sw.Elapsed.TotalSeconds);

                        // Read
                        ulong sink = 0;
                        sw.Restart();
                        for (int k = 0; k < iters && !ct.IsCancellationRequested; k++)
                            for (ulong i = 0; i < count; i += 4)
                                sink ^= pa[i] ^ pa[i + 1] ^ pa[i + 2] ^ pa[i + 3];
                        sw.Stop();
                        if (sink == 1) Log("sink");
                        res.ReadGBps = ((sizeBytes * (ulong)iters) / (1024.0 * 1024.0 * 1024.0)) / Math.Max(0.001, sw.Elapsed.TotalSeconds);

                        // Copy
                        sw.Restart();
                        for (int k = 0; k < iters && !ct.IsCancellationRequested; k++)
                            Buffer.MemoryCopy(pa, pb, sizeBytes, sizeBytes);
                        sw.Stop();
                        res.CopyGBps = ((sizeBytes * 2UL * (ulong)iters) / (1024.0 * 1024.0 * 1024.0)) / Math.Max(0.001, sw.Elapsed.TotalSeconds);
                    }
                }
                return res;
            }, ct);
        }

        public void InjectDemoScenario(int scenario)
        {
            RamErrorRecord dummy;
            while (_errors.TryDequeue(out dummy)) { }
            _faultyPhysicalPages.Clear();
            Interlocked.Exchange(ref _totalErrors, 0);

            ulong baseVa = 0x000001A4F0200000UL;
            ulong basePa = 0x0000000214A00000UL;

            Action<string, ulong, ulong, ulong, ulong> addDemo = (pat, va, pa, exp, act) =>
            {
                Interlocked.Increment(ref _totalErrors);
                _faultyPhysicalPages.TryAdd(pa & ~0xFFFUL, 1);
                var rec = new RamErrorRecord
                {
                    Timestamp = DateTime.Now,
                    PatternName = pat,
                    VirtualAddress = va,
                    PhysicalAddress = pa,
                    HasPhysicalAddress = true,
                    Expected = exp,
                    Actual = act
                };
                _errors.Enqueue(rec);
                var h = OnErrorFound;
                if (h != null) h(rec);
            };

            if (scenario == 0)
            {
                Log("[DEMO] Kịch bản 1: Lỗi 1 chip C1 (Kênh A · 2 mặt Rank 0/1) với địa chỉ vật lý AWE.");
                var demoPas = AddressMapper.GenerateAddressesOnChannel(MemControllerFamily.IntelCore12to14, true, 0, 8, basePa);
                for (int i = 0; i < demoPas.Count; i++)
                    addDemo("Own Address (Demo C1)", baseVa + (ulong)(i * 4096), demoPas[i], 0xAAAAAAAAAAAAAAAAUL, 0xAAAAAAAAAAAAAAAAUL ^ (1UL << (i % 4)));
            }
            else if (scenario == 1)
            {
                Log("[DEMO] Kịch bản 2: Lỗi Stuck-at-1 đơn lẻ tại Bit 18 (Chip C3).");
                for (int i = 0; i < 6; i++)
                    addDemo("March C- (Demo Bit 18)", baseVa + (ulong)(i * 4096), basePa + (ulong)(i * 4096), 0x0000000000000000UL, 1UL << 18);
            }
            else if (scenario == 2)
            {
                Log("[DEMO] Kịch bản 3: Lỗi rải toàn bộ 8 chip (Chân vàng bẩn / XMP / IMC).");
                for (int lane = 0; lane < 8; lane++)
                    addDemo("Rowhammer/Random (Demo XMP)", baseVa + (ulong)(lane * 4096), basePa + (ulong)(lane * 4096), 0xF0F0F0F0F0F0F0F0UL, 0xF0F0F0F0F0F0F0F0UL ^ (1UL << (lane * 8 + 2)));
            }
            else
            {
                Log("[DEMO] Kịch bản 4: Nghi đứt/chập đường Địa chỉ Bit A17 (2^17 = 128 KB) — Cảnh báo KHÔNG nhấc nhầm chip nhớ!");
                var addrErrs = AddressLineFaultDetector.CreateSyntheticAddressLineErrors(basePa);
                foreach (var ae in addrErrs)
                    addDemo(ae.PatternName, ae.VirtualAddress, ae.PhysicalAddress, ae.Expected, ae.Actual);
            }
        }

        public FaultDiagnosis AnalyzeErrors(WheaErrorSummary whea, int stickCount)
        {
            var fakeSticks = new List<RamStickInfo>();
            for (int i = 0; i < stickCount; i++) fakeSticks.Add(new RamStickInfo { DeviceLocator = "Slot " + (i + 1) });
            return AnalyzeErrors(whea, fakeSticks, null, null, null, null);
        }

        public FaultDiagnosis AnalyzeErrors(
            WheaErrorSummary whea,
            List<RamStickInfo> sticks,
            SpdDecodeResult spd = null,
            DimmLocateResult loc = null,
            ThermalAnalysis therm = null,
            BsodHistoryReport bsod = null)
        {
            var diag = new FaultDiagnosis();
            var list = _errors.ToArray();
            int stickCount = sticks != null ? sticks.Count : 0;
            diag.TotalErrors = Interlocked.Read(ref _totalErrors);
            var unique = new HashSet<ulong>();
            long z2o = 0, o2z = 0;

            foreach (var e in list)
            {
                unique.Add(e.HasPhysicalAddress ? e.PhysicalAddress : e.VirtualAddress);
                ulong mask = e.XorMask;
                diag.CombinedXorMask |= mask;
                if (((~e.Expected) & e.Actual) != 0) z2o++;
                if ((e.Expected & (~e.Actual)) != 0) o2z++;
                for (int lane = 0; lane < 8; lane++)
                    if (((mask >> (lane * 8)) & 0xFFUL) != 0) diag.LaneErrorCounts[lane]++;
            }
            diag.UniqueAddresses = unique.Count;
            diag.FaultyPhysicalPages = _faultyPhysicalPages.Keys.OrderBy(k => k).ToList();
            diag.AddressLineCheck = AddressLineFaultDetector.Analyze(list);
            diag.XmpCheck = XmpOverclockDetector.Analyze(sticks, spd, diag);

            if (diag.TotalErrors == 0 && (whea == null || whea.TotalEvents == 0))
            {
                diag.HealthScore = 100;
                diag.FaultClassification = "Hoàn hảo (0 lỗi)";
                diag.Verdict = "KẾT QUẢ: KHÔNG PHÁT HIỆN LỖI RAM trên vùng đã kiểm tra (Điểm sức khỏe: 100/100).";
                diag.DecisionTreeSteps = FaultDecisionTreeBuilder.Build(diag, whea, sticks, loc, therm, diag.AddressLineCheck, diag.XmpCheck, bsod);
                return diag;
            }

            if (diag.TotalErrors == 0 && whea != null && whea.TotalEvents > 0)
            {
                diag.HealthScore = whea.UncorrectedEvents > 0 ? 35 : 70;
                diag.FaultClassification = "Lỗi ECC/WHEA ẩn";
                diag.Verdict = string.Format("KẾT QUẢ: Phần mềm không thấy lỗi nhưng phần cứng ECC/WHEA ghi nhận {0} sự kiện ({1} không sửa được).", whea.TotalEvents, whea.UncorrectedEvents);
                diag.Recommendations.Add("• Kiểm tra lại thanh RAM ECC trong Event Viewer (WHEA-Logger) và thay thanh báo lỗi sớm.");
                diag.DecisionTreeSteps = FaultDecisionTreeBuilder.Build(diag, whea, sticks, loc, therm, diag.AddressLineCheck, diag.XmpCheck, bsod);
                return diag;
            }

            int faultyBits = 0;
            for (int b = 0; b < 64; b++) if (((diag.CombinedXorMask >> b) & 1UL) != 0) faultyBits++;
            int faultyLanes = diag.LaneErrorCounts.Count(c => c > 0);
            string flipType = (z2o > 0 && o2z == 0) ? "Stuck-at-1 (0→1)" : ((o2z > 0 && z2o == 0) ? "Stuck-at-0 (1→0)" : "Lật bit hỗn hợp (0↔1)");

            diag.HealthScore = Math.Max(5, 80 - (int)Math.Min(50, diag.TotalErrors * 3) - faultyLanes * 5);
            diag.Verdict = string.Format("KẾT QUẢ: PHÁT HIỆN {0} LỖI ({1} địa chỉ) • Dạng lỗi: {2} • Điểm: {3}/100.", diag.TotalErrors, diag.UniqueAddresses, flipType, diag.HealthScore);

            if (diag.AddressLineCheck != null && diag.AddressLineCheck.IsSuspect)
            {
                diag.FaultClassification = string.Format("Nghi lỗi Đường địa chỉ (Bit A{0}) / Khe DIMM", diag.AddressLineCheck.SuspectBit >= 0 ? diag.AddressLineCheck.SuspectBit : 12);
                diag.Details.Add("• " + diag.AddressLineCheck.Summary);
                diag.Recommendations.Add("• KHÔNG vội nhấc chip dữ liệu DQ! Hãy vệ sinh chân vàng RAM, kiểm tra khe DIMM và đo đường địa chỉ CA/RA/BG/BA trước.");
            }
            else if (faultyBits == 1)
            {
                diag.FaultClassification = "Lỗi 1 bit đơn lẻ (" + flipType + ")";
                diag.Details.Add("• Phân loại: Hỏng đúng 1 cell/đường bit duy nhất (" + flipType + ").");
                diag.Recommendations.Add("• Nếu là RAM thanh tháo rời: thay đúng chip thuộc lane bị tô đỏ (dùng 'Dò nhiệt 2 mặt' nếu là RAM 2 mặt).");
                diag.Recommendations.Add("• Nếu là RAM hàn onboard laptop: vào 'Cứu hộ & Nhật ký -> Khóa PFN Onboard' để khóa vĩnh viễn trang nhớ lỗi bằng 1 chạm!");
            }
            else if (faultyLanes == 1)
            {
                diag.FaultClassification = "Lỗi cục bộ 1 chip nhớ (1 byte lane)";
                diag.Details.Add("• Phân loại: Lỗi gói gọn trong 1 lane 8-bit -> nghi ngờ hỏng đúng 1 chip IC (hoặc cặp DQ trước/sau).");
                diag.Recommendations.Add("• Dùng 'Dò nhiệt 2 mặt Geiger' kết hợp khò ~60°C / xịt lạnh để xác định chip mặt trước hay mặt sau trước khi nhấc chip.");
            }
            else if (faultyLanes >= 5)
            {
                diag.FaultClassification = "Lỗi diện rộng (XMP / Tiếp xúc / IMC)";
                diag.Details.Add("• Phân loại: Lỗi rải khắp nhiều chip (" + faultyLanes + "/8 lane) -> KHÔNG phải chết 1 chip đơn lẻ.");
                diag.Recommendations.Add("• Vệ sinh chân vàng RAM & khe DIMM; tắt XMP/EXPO về xung mặc định (JEDEC) hoặc tăng nhẹ VDIMM / nới tRFC.");
                diag.Recommendations.Add("• Kiểm tra lại chân socket CPU (IMC) hoặc nguồn điện trên mainboard.");
            }
            else
            {
                diag.FaultClassification = "Lỗi đa lane (" + faultyLanes + " lane)";
                diag.Details.Add(string.Format("• Phân loại: Lỗi xuất hiện ở {0} lane dữ liệu -> có thể nhiều chip hỏng hoặc lỗi đường địa chỉ/lệnh chung.", faultyLanes));
                diag.Recommendations.Add("• Dùng 'Wizard Đảo khe / Tách thanh' test TỪNG THANH một để loại trừ lỗi xen kẽ kênh.");
            }

            if (diag.XmpCheck != null && diag.XmpCheck.IsOverclocked)
                diag.Details.Add("• " + diag.XmpCheck.Summary);

            if (stickCount > 1)
                diag.Details.Add(string.Format("• Lưu ý đa kênh: Máy đang lắp {0} kênh/thanh RAM xen kẽ. Hãy test TỪNG THANH một để chốt chính xác thanh lỗi.", stickCount));

            for (int lane = 0; lane < 8; lane++)
                if (diag.LaneErrorCounts[lane] > 0)
                    diag.Details.Add(string.Format("  - Chip/Lane C{0} (bit {1}..{2}): {3} lỗi", lane + 1, lane * 8, lane * 8 + 7, diag.LaneErrorCounts[lane]));

            diag.DecisionTreeSteps = FaultDecisionTreeBuilder.Build(diag, whea, sticks, loc, therm, diag.AddressLineCheck, diag.XmpCheck, bsod);
            return diag;
        }

        public static string ExportHtmlReport(
            string folder,
            SystemMachineInfo machine,
            MemoryStatusInfo mem,
            List<RamStickInfo> sticks,
            FaultDiagnosis diag,
            WheaErrorSummary whea,
            IReadOnlyList<RamErrorRecord> errors,
            IReadOnlyList<PatternRunResult> patternResults,
            BenchmarkResult bench,
            List<LatencyPoint> latencyPts,
            ulong testedMB,
            TimeSpan elapsed,
            double avgSpeedMBps,
            bool usedAwe,
            string caseId = "",
            long reclaimedMB = 0,
            TestHistoryEntry previousRun = null,
            SpdDecodeResult spdDump = null,
            DimmLocateResult dimmLocate = null,
            ThermalAnalysis thermal = null,
            List<ThermalSample> thermalSamples = null,
            BsodHistoryReport bsodReport = null,
            string shareUrl = "")
        {
            string safeCase = string.IsNullOrWhiteSpace(caseId) ? "" : ("_" + System.Text.RegularExpressions.Regex.Replace(caseId.Trim(), @"[^a-zA-Z0-9_-]", ""));
            string fileName = string.Format("BaoCao_RAM{0}_{1:yyyyMMdd_HHmmss}.html", safeCase, DateTime.Now);
            string fullPath = Path.Combine(folder, fileName);
            double totalMB = mem.TotalPhysicalBytes / (1024.0 * 1024.0);
            double covPct = totalMB > 0 ? Math.Min(100.0, (testedMB * 100.0) / totalMB) : 0;

            var sb = new StringBuilder();
            sb.AppendLine("<!DOCTYPE html><html lang='vi'><head><meta charset='utf-8'>");
            sb.AppendLine(string.Format("<title>Báo cáo chẩn đoán RAM — RamTest Pro v{0}</title>", Updater.CurrentVersion));
            sb.AppendLine("<style>");
            sb.AppendLine("*{box-sizing:border-box}");
            sb.AppendLine("body{font-family:'Segoe UI',Arial,sans-serif;background:#14161A;color:#E8ECF2;margin:20px auto;max-width:1160px;padding:0 16px;line-height:1.5;font-size:13.5px}");
            sb.AppendLine(".hdr{background:#0F1114;border:1px solid #303540;border-radius:3px;padding:16px 18px;margin-bottom:14px;overflow:hidden}");
            sb.AppendLine(".card{background:#1B1E24;border-radius:3px;padding:16px 18px;margin-bottom:14px;border:1px solid #303540}");
            sb.AppendLine(".grid{display:grid;grid-template-columns:repeat(4,1fr);gap:1px;background:#303540;border:1px solid #303540;border-radius:3px;margin-bottom:14px;overflow:hidden}");
            sb.AppendLine(".kpi{background:#0F1114;padding:12px 14px;border-left:2px solid #7DAEF8}");
            sb.AppendLine(".kpi small{color:#8E97A4;display:block;font-size:11.5px;font-weight:600} .kpi b{font-size:19px;color:#E8ECF2;font-family:Consolas,'Cascadia Mono',monospace;font-variant-numeric:tabular-nums;display:block;margin:2px 0}");
            sb.AppendLine("h1{color:#E8ECF2;font-size:19px;margin:0 0 6px;font-weight:600} h2{color:#7DAEF8;font-size:15px;margin:0 0 10px;padding-bottom:6px;border-bottom:1px solid #303540;font-weight:600} h3{color:#E8ECF2;font-size:13.5px;margin:12px 0 6px}");
            sb.AppendLine("table{width:100%;border-collapse:collapse;margin-top:8px}");
            sb.AppendLine("th,td{border:1px solid #303540;padding:6px 9px;text-align:left;font-size:12.5px} th{background:#0F1114;color:#8E97A4;font-weight:600}");
            sb.AppendLine("code,pre,.num{font-family:Consolas,'Cascadia Mono',monospace;font-variant-numeric:tabular-nums}");
            sb.AppendLine("code{background:#0F1114;border:1px solid #303540;color:#7DAEF8;padding:1px 5px;border-radius:2px;font-size:12px}");
            sb.AppendLine(".ok{color:#4AC26B;font-weight:700} .err{color:#E84D4A;font-weight:700} .warn{color:#E3B341;font-weight:700} .muted{color:#8E97A4}");
            sb.AppendLine("pre{background:#0F1114;border:1px solid #303540;padding:11px;border-radius:2px;overflow:auto;color:#4AC26B;font-size:12px}");
            sb.AppendLine(".btn{background:#1F57B8;color:#FFFFFF;border:1px solid #3B76D9;padding:8px 15px;border-radius:2px;font-weight:600;cursor:pointer;float:right;font-size:12.5px}");
            sb.AppendLine(".note-box{background:#0F1114;border:1px solid #303540;border-left:2px solid #E84D4A;padding:10px 12px;border-radius:2px;margin:10px 0}");
            sb.AppendLine(".note-box.warn-box{border-left-color:#E3B341;background:#1A1710}");
            sb.AppendLine(".note-box.err-box{border-left-color:#E84D4A;background:#1F1315}");
            sb.AppendLine(".note-box.info-box{border-left-color:#7DAEF8}");
            sb.AppendLine("@media print{.btn{display:none} body{background:#fff;color:#000;margin:12px} .hdr,.card,.kpi,.note-box,pre{background:#fff;border-color:#cbd5e1;color:#000} .grid{background:#cbd5e1;border-color:#cbd5e1} th{background:#f1f5f9;color:#0f172a} h1,h2,h3,.kpi b{color:#000}}");
            sb.AppendLine("</style></head><body>");

            sb.AppendLine("<div class='hdr'>");
            sb.AppendLine("<button class='btn' onclick='window.print()'>In / Lưu PDF</button>");
            if (!string.IsNullOrEmpty(shareUrl))
            {
                string qrSvg = QrCodeGenerator.ToSvg(shareUrl, 90);
                if (!string.IsNullOrEmpty(qrSvg))
                    sb.AppendLine("<div style='float:right;margin-right:12px;text-align:center'>" + qrSvg + "<div style='font-size:10.5px;color:#8E97A4;margin-top:3px;font-family:Consolas,monospace'>Quét QR xem Web</div></div>");
            }
            sb.AppendLine(string.Format("<h1>Phiếu kiểm tra &amp; chẩn đoán RAM — RamTest Pro v{0}</h1>", Updater.CurrentVersion));
            sb.AppendLine(string.Format("<p class='muted' style='margin:0'>{0}Ngày xuất: <b style='color:#E8ECF2'>{1:dd/MM/yyyy HH:mm:ss}</b> | Máy: <b style='color:#E8ECF2'>{2}</b> | CPU: <b style='color:#E8ECF2'>{3}</b> ({4} luồng) | OS: <b style='color:#E8ECF2'>{5}</b></p>",
                string.IsNullOrWhiteSpace(caseId) ? "" : ("Mã ca: <b style='color:#7DAEF8'>" + System.Net.WebUtility.HtmlEncode(caseId) + "</b> | "),
                DateTime.Now,
                System.Net.WebUtility.HtmlEncode(machine != null ? machine.MachineName : Environment.MachineName),
                System.Net.WebUtility.HtmlEncode(machine != null ? machine.CpuName : ""),
                machine != null ? machine.LogicalProcessors : Environment.ProcessorCount,
                System.Net.WebUtility.HtmlEncode(machine != null ? machine.OsVersion : "")));
            sb.AppendLine("</div>");

            // KPI Row
            sb.AppendLine("<div class='grid'>");
            sb.AppendLine(string.Format("<div class='kpi' style='border-left-color:{0}'><small>Điểm sức khỏe RAM</small><b style='color:{0}'>{1} / 100</b></div>", diag.HealthScore >= 90 ? "#4AC26B" : (diag.HealthScore >= 60 ? "#E3B341" : "#E84D4A"), diag.HealthScore));
            sb.AppendLine(string.Format("<div class='kpi' style='border-left-color:#7DAEF8'><small>Độ phủ RAM vật lý</small><b>{0} MB ({1:0.0}%)</b><small>Tổng {2:0.##} GB{3}</small></div>",
                testedMB, covPct, mem.TotalGB, reclaimedMB > 0 ? (" | Thu hồi Standby +" + reclaimedMB + " MB") : ""));
            sb.AppendLine(string.Format("<div class='kpi' style='border-left-color:#7DAEF8'><small>Tốc độ TB / Thời lượng</small><b>{0:0.0} MB/s</b><small>Thời lượng: {1:hh\\:mm\\:ss}</small></div>", avgSpeedMBps, elapsed));
            sb.AppendLine(string.Format("<div class='kpi' style='border-left-color:{0}'><small>Tổng lỗi / WHEA-ECC</small><b style='color:{0}'>{1} / {2}</b><small>{3} | {4}</small></div>",
                (diag.TotalErrors == 0 && (whea == null || whea.TotalEvents == 0)) ? "#4AC26B" : "#E84D4A",
                diag.TotalErrors, whea != null ? whea.TotalEvents : 0,
                NativeMemoryOps.HasAvx2 ? "AVX2 VMOVNTDQ+CLFLUSH" : (NativeMemoryOps.IsNativeAvailable ? "MOVNTI+CLFLUSH" : "Managed"),
                usedAwe ? "AWE Physical" : "VirtualAlloc"));
            sb.AppendLine("</div>");

            if (previousRun != null)
            {
                sb.AppendLine("<div class='card'><h2>Đối chiếu với lần kiểm tra trước (Trước / Sau)</h2>");
                sb.AppendLine(string.Format("<p><b>Lần trước ({0}):</b> {1} MB ({2:0.0}%) | Lỗi: <span class='{3}'>{4}</span> (WHEA: {5}) | Điểm: <b>{6}/100</b>{7}</p>",
                    System.Net.WebUtility.HtmlEncode(previousRun.Timestamp), previousRun.TestedMB, previousRun.CoveragePct,
                    previousRun.TotalErrors == 0 ? "ok" : "err", previousRun.TotalErrors, previousRun.WheaErrors, previousRun.HealthScore,
                    string.IsNullOrEmpty(previousRun.Lanes) ? "" : (" | Chip lỗi cũ: <b>" + System.Net.WebUtility.HtmlEncode(previousRun.Lanes) + "</b>")));
                sb.AppendLine(string.Format("<p><b>Lần này:</b> {0} MB ({1:0.0}%) | Lỗi: <span class='{2}'>{3}</span> (WHEA: {4}) | Điểm: <b>{5}/100</b></p></div>",
                    testedMB, covPct, diag.TotalErrors == 0 ? "ok" : "err", diag.TotalErrors, whea != null ? whea.TotalEvents : 0, diag.HealthScore));
            }

            // 1. Verdict & Diagnosis + Faulty RAM Locator
            sb.AppendLine("<div class='card'><h2>1. Kết luận, Định vị thanh/chip lỗi &amp; Khuyến nghị</h2>");
            sb.AppendLine(string.Format("<p class='{0}'>{1}</p>", diag.TotalErrors == 0 ? "ok" : "err", System.Net.WebUtility.HtmlEncode(diag.Verdict)));
            if (diag.TotalErrors > 0 || (whea != null && whea.TotalEvents > 0))
            {
                var badChips = new List<string>();
                for (int i = 0; i < 8; i++)
                    if (diag.LaneErrorCounts[i] > 0)
                        badChips.Add(string.Format("C{0} (bit {1}-{2}: {3} lỗi)", i + 1, i * 8, i * 8 + 7, diag.LaneErrorCounts[i]));
                bool isLpddr = sticks != null && sticks.Any(s => (s.MemoryType ?? "").ToUpperInvariant().Contains("LPDDR"));
                string note;
                if (isLpddr)
                {
                    var s0 = sticks[0];
                    note = string.Format("<b>[ONBOARD]</b> RAM HÀN ONBOARD ({0} {1} MT/s | {2} {3}): Lỗi trên byte lane <b>{4}</b>. Dùng script <code>bcdedit {{badmemory}}</code> bên dưới để cách ly trang vật lý lỗi hoặc đóng lại chip nhớ.",
                        System.Net.WebUtility.HtmlEncode(s0.MemoryType), s0.SpeedMHz, System.Net.WebUtility.HtmlEncode(s0.Manufacturer), System.Net.WebUtility.HtmlEncode(s0.PartNumber),
                        System.Net.WebUtility.HtmlEncode(badChips.Count > 0 ? string.Join(", ", badChips) : "chưa rõ"));
                }
                else if (sticks != null && sticks.Count == 1)
                {
                    var s = sticks[0];
                    note = string.Format("<b>[CHỐT THANH LỖI]</b> <b>{0} — {1} MB {2} {3} MT/s | {4} ({5})</b>{6}",
                        System.Net.WebUtility.HtmlEncode(s.DeviceLocator), s.CapacityMB, System.Net.WebUtility.HtmlEncode(s.MemoryType), s.SpeedMHz,
                        System.Net.WebUtility.HtmlEncode(s.Manufacturer), System.Net.WebUtility.HtmlEncode(s.PartNumber),
                        badChips.Count > 0 ? ("<br><b>[Vị trí chip lỗi]</b> <b>" + System.Net.WebUtility.HtmlEncode(string.Join(" | ", badChips)) + "</b>") : "");
                }
                else if (sticks != null && sticks.Count > 1)
                {
                    note = string.Format("<b>[CẢNH BÁO]</b> ĐANG CẮM {0} THANH XEN KẼ KÊNH: Windows không phân biệt được thanh nào đang lỗi ở lane <b>{1}</b>. Hãy tháo ra test <b>TỪNG THANH MỘT</b> để chốt đúng thanh hỏng trước khi nhấc chip.",
                        sticks.Count, System.Net.WebUtility.HtmlEncode(badChips.Count > 0 ? string.Join(", ", badChips) : "chưa rõ"));
                }
                else
                {
                    note = "<b>[Chip lỗi]</b> Phát hiện lỗi ở lane <b>" + System.Net.WebUtility.HtmlEncode(badChips.Count > 0 ? string.Join(", ", badChips) : "chưa rõ") + "</b>.";
                }
                sb.AppendLine("<div class='note-box'>" + note + "</div>");
            }
            sb.AppendLine(string.Format("<p>Phân loại: <b>{0}</b> | Địa chỉ lỗi duy nhất: <b class='num'>{1}</b> | Trang vật lý PFN lỗi: <b class='num'>{2}</b></p>",
                System.Net.WebUtility.HtmlEncode(diag.FaultClassification), diag.UniqueAddresses, diag.FaultyPhysicalPages.Count));
            if (diag.AddressLineCheck != null && diag.AddressLineCheck.IsSuspect)
                sb.AppendLine("<div class='note-box err-box'><b>" + System.Net.WebUtility.HtmlEncode(diag.AddressLineCheck.Summary) + "</b></div>");
            if (diag.XmpCheck != null && diag.XmpCheck.IsOverclocked)
                sb.AppendLine("<div class='note-box warn-box'>" + System.Net.WebUtility.HtmlEncode(diag.XmpCheck.Summary) + "</div>");
            if (diag.DecisionTreeSteps != null && diag.DecisionTreeSteps.Count > 0)
            {
                sb.AppendLine("<div class='note-box info-box'><b style='color:#7DAEF8'>[Quyết định xử lý]</b><br>");
                foreach (var st in diag.DecisionTreeSteps)
                    sb.AppendLine("<div style='margin-top:4px'>" + System.Net.WebUtility.HtmlEncode(st) + "</div>");
                sb.AppendLine("</div>");
            }
            foreach (var d in diag.Details) sb.AppendLine("<p>" + System.Net.WebUtility.HtmlEncode(d) + "</p>");
            foreach (var r in diag.Recommendations) sb.AppendLine("<p class='warn'>" + System.Net.WebUtility.HtmlEncode(r) + "</p>");
            if (diag.FaultyPhysicalPages.Count > 0)
            {
                sb.AppendLine("<h3>Lệnh cách ly trang RAM hỏng (Windows BadMemoryList cho RAM Onboard)</h3>");
                sb.AppendLine("<pre>" + System.Net.WebUtility.HtmlEncode(AweMemoryManager.BuildBadMemoryScript(diag.FaultyPhysicalPages)) + "</pre>");
            }
            sb.AppendLine("</div>");

            // SPD / Firmware Integrity + Optional Deep Dump Card
            var spdWarns = HardwareInfo.CheckSmbiosSpdIntegrity(mem, sticks);
            sb.AppendLine("<div class='card'><h2>Kiểm tra SPD / Firmware RAM (SMBIOS Integrity &amp; JEDEC Dump)</h2>");
            if (spdWarns.Count > 0)
            {
                foreach (var w in spdWarns)
                    sb.AppendLine("<p class='warn'>[Cảnh báo] " + System.Net.WebUtility.HtmlEncode(w) + "</p>");
                sb.AppendLine("<p class='muted'><b>Hướng dẫn nạp lại SPD/FW khi lỗi:</b> Dùng mạch nạp SPD ngoài (Arduino SPD-Reader-Writer, RT809H hoặc CH341A + đế chuyển), đọc file <code>.bin</code> từ thanh RAM <b>cùng mã Part Number</b> còn sống rồi nạp sang thanh lỗi (hoặc thay chip EEPROM mới nếu bị khóa ghi PSWP).</p>");
            }
            else
            {
                sb.AppendLine("<p class='ok'>[OK] SPD / SMBIOS bình thường — Đọc đủ thông số thanh RAM, không phát hiện lệch dung lượng hay tốc độ 0 MT/s.</p>");
            }
            if (spdDump != null && spdDump.ValidFile)
            {
                sb.AppendLine("<h3>Phân tích chuyên sâu file Dump SPD (" + System.Net.WebUtility.HtmlEncode(spdDump.FileName) + ")</h3>");
                sb.AppendLine("<table><tr><th>Chuẩn / Dạng</th><th>Hãng Module</th><th>Hãng Die Chip</th><th>Part Number</th><th>Cấu trúc (Geometry)</th><th>Timing JEDEC</th><th>Profile</th><th>CRC-16</th></tr>");
                sb.AppendLine(string.Format("<tr><td><b>{0} {1}</b> ({2})</td><td>{3}</td><td><b>{4}</b></td><td><code>{5}</code></td><td>{6}</td><td>{7}</td><td>{8}</td><td class='{9}'>{10}</td></tr></table>",
                    System.Net.WebUtility.HtmlEncode(spdDump.DramGeneration), System.Net.WebUtility.HtmlEncode(spdDump.ModuleType), System.Net.WebUtility.HtmlEncode(spdDump.VoltageText),
                    System.Net.WebUtility.HtmlEncode(spdDump.ModuleManufacturer), System.Net.WebUtility.HtmlEncode(spdDump.DieManufacturer),
                    System.Net.WebUtility.HtmlEncode(spdDump.PartNumber), System.Net.WebUtility.HtmlEncode(spdDump.GeometrySummary),
                    System.Net.WebUtility.HtmlEncode(spdDump.TimingSummary), System.Net.WebUtility.HtmlEncode(spdDump.ProfileSummary),
                    spdDump.AllCrcValid ? "ok" : "err", System.Net.WebUtility.HtmlEncode(spdDump.CrcSummaryText)));
                foreach (var lw in spdDump.LinterWarnings)
                    sb.AppendLine("<p class='warn'>[Linter] " + System.Net.WebUtility.HtmlEncode(lw) + "</p>");
            }
            sb.AppendLine("</div>");

            // Physical Address -> Channel / Rank / Bank / Row DIMM Locator Card
            if (dimmLocate != null && (dimmLocate.ErrorsWithPhysical > 0 || !string.IsNullOrEmpty(dimmLocate.Verdict)))
            {
                sb.AppendLine("<div class='card'><h2>Định vị Kênh / Rank / Bank / Row (Giải mã địa chỉ vật lý - DIMM)</h2>");
                sb.AppendLine(string.Format("<p><b>Hồ sơ IMC:</b> {0} | <b>Độ tin cậy:</b> <span class='{1}'>{2}</span> | <b>Kênh A / B:</b> <span class='num'>{3} / {4}</span> | <b>Rank 0 / 1:</b> <span class='num'>{5} / {6}</span></p>",
                    System.Net.WebUtility.HtmlEncode(dimmLocate.ProfileName),
                    dimmLocate.ConfidenceColor == "ok" ? "ok" : (dimmLocate.ConfidenceColor == "err" ? "err" : "warn"),
                    System.Net.WebUtility.HtmlEncode(dimmLocate.Confidence),
                    dimmLocate.ChannelCounts[0], dimmLocate.ChannelCounts[1],
                    dimmLocate.RankCounts[0], dimmLocate.RankCounts[1]));
                sb.AppendLine("<p class='" + (dimmLocate.ConfidenceColor == "err" ? "err" : "warn") + "'>" + System.Net.WebUtility.HtmlEncode(dimmLocate.Verdict) + "</p>");
                sb.AppendLine("</div>");
            }

            // Thermal & Voltage Analysis Card
            if (thermal != null && thermal.SampleCount > 0)
            {
                sb.AppendLine("<div class='card'><h2>Nhiệt độ &amp; Điện áp trong lúc test (Phân biệt Lỗi Nóng vs Lỗi Cứng)</h2>");
                string tCss = thermal.ClassColor == "ok" ? "ok" : (thermal.ClassColor == "err" ? "err" : "warn");
                sb.AppendLine(string.Format("<p><b>Nguồn cảm biến:</b> {0} | <b>Phân loại:</b> <span class='{1}'>{2}</span> | <b>CPU:</b> <span class='num'>{3}</span> | <b>RAM:</b> <span class='num'>{4}</span> | <b>Vcore/VDIMM:</b> <span class='num'>{5} / {6}</span></p>",
                    System.Net.WebUtility.HtmlEncode(thermal.Source), tCss, System.Net.WebUtility.HtmlEncode(thermal.Classification),
                    double.IsNaN(thermal.CpuMax) ? "--" : string.Format("{0:0}–{1:0}°C", thermal.CpuMin, thermal.CpuMax),
                    double.IsNaN(thermal.RamMax) ? "--" : string.Format("{0:0}–{1:0}°C", thermal.RamMin, thermal.RamMax),
                    double.IsNaN(thermal.VcoreMax) ? "--" : string.Format("{0:0.00}V", thermal.VcoreMax),
                    double.IsNaN(thermal.VdimmMax) ? "--" : string.Format("{0:0.00}V", thermal.VdimmMax)));
                sb.AppendLine("<p>" + System.Net.WebUtility.HtmlEncode(thermal.Verdict) + "</p>");
                var pts = ThermalMonitor.Downsample(thermalSamples, 50);
                if (pts.Count >= 2)
                {
                    double maxT = 70, minT = 25, maxS = Math.Max(1, pts[pts.Count - 1].Seconds);
                    long maxE = 1;
                    foreach (var p in pts)
                    {
                        if (!double.IsNaN(p.CpuTempC) && p.CpuTempC > maxT) maxT = p.CpuTempC;
                        if (!double.IsNaN(p.RamTempC) && p.RamTempC > maxT) maxT = p.RamTempC;
                        if (p.CumulativeErrors > maxE) maxE = p.CumulativeErrors;
                    }
                    var cpuPoly = new StringBuilder();
                    var ramPoly = new StringBuilder();
                    var errPoly = new StringBuilder();
                    var inv = System.Globalization.CultureInfo.InvariantCulture;
                    foreach (var p in pts)
                    {
                        double x = 40 + (p.Seconds / maxS) * 760;
                        double ye = 140 - (p.CumulativeErrors / (double)maxE) * 115;
                        errPoly.AppendFormat(inv, "{0:0.0},{1:0.0} ", x, ye);
                        if (!double.IsNaN(p.CpuTempC)) cpuPoly.AppendFormat(inv, "{0:0.0},{1:0.0} ", x, 140 - ((p.CpuTempC - minT) / Math.Max(1, maxT - minT)) * 115);
                        if (!double.IsNaN(p.RamTempC)) ramPoly.AppendFormat(inv, "{0:0.0},{1:0.0} ", x, 140 - ((p.RamTempC - minT) / Math.Max(1, maxT - minT)) * 115);
                    }
                    sb.AppendLine("<svg width='100%' height='165' viewBox='0 0 840 165' xmlns='http://www.w3.org/2000/svg'>");
                    sb.AppendLine("<rect x='40' y='20' width='760' height='120' fill='#0F1114' stroke='#303540'/>");
                    sb.AppendLine("<line x1='40' y1='50' x2='800' y2='50' stroke='#242933' stroke-dasharray='2,4'/><line x1='40' y1='80' x2='800' y2='80' stroke='#242933' stroke-dasharray='2,4'/><line x1='40' y1='110' x2='800' y2='110' stroke='#242933' stroke-dasharray='2,4'/>");
                    if (errPoly.Length > 0 && pts[pts.Count - 1].CumulativeErrors > 0)
                        sb.AppendLine("<polyline fill='none' stroke='#E84D4A' stroke-width='2.0' points='" + errPoly + "'/>");
                    if (cpuPoly.Length > 0)
                        sb.AppendLine("<polyline fill='none' stroke='#E3B341' stroke-width='1.8' points='" + cpuPoly + "'/>");
                    if (ramPoly.Length > 0)
                        sb.AppendLine("<polyline fill='none' stroke='#7DAEF8' stroke-width='2.0' points='" + ramPoly + "'/>");
                    sb.AppendLine(string.Format("<rect x='42' y='6' width='8' height='8' fill='#E3B341'/><text x='54' y='14' fill='#E3B341' font-size='11' font-family='Segoe UI'>CPU °C</text><rect x='110' y='6' width='8' height='8' fill='#7DAEF8'/><text x='122' y='14' fill='#7DAEF8' font-size='11' font-family='Segoe UI'>RAM °C</text><rect x='180' y='6' width='8' height='8' fill='#E84D4A'/><text x='192' y='14' fill='#E84D4A' font-size='11' font-family='Segoe UI'>Lỗi tích lũy (max {0})</text>", maxE));
                    sb.AppendLine(string.Format("<text x='40' y='156' fill='#8E97A4' font-size='10' font-family='Consolas'>0s</text><text x='770' y='156' fill='#8E97A4' font-size='10' font-family='Consolas'>{0:0}s</text>", maxS));
                    sb.AppendLine("</svg>");
                }
                sb.AppendLine("</div>");
            }

            // 2. Per-Test Results (all executed algorithms)
            sb.AppendLine("<div class='card'><h2>2. Chi tiết từng bài kiểm tra (" + (patternResults != null ? patternResults.Count : 0) + " lượt)</h2>");
            if (patternResults != null && patternResults.Count > 0)
            {
                sb.AppendLine("<table><tr><th>Vòng</th><th>Thuật toán</th><th>Thời gian (s)</th><th>Số lỗi</th><th>Trạng thái</th></tr>");
                foreach (var pr in patternResults)
                {
                    sb.AppendLine(string.Format("<tr><td>#{0}</td><td>{1}</td><td>{2:0.00} s</td><td>{3}</td><td class='{4}'>{5}</td></tr>",
                        pr.PassNumber, System.Net.WebUtility.HtmlEncode(pr.PatternName), pr.DurationSeconds, pr.ErrorsFound,
                        pr.Passed ? "ok" : "err", pr.Passed ? "PASS" : "FAIL"));
                }
                sb.AppendLine("</table>");
            }
            else
            {
                sb.AppendLine("<p>Chưa có lượt test nào được thực thi trong phiên này.</p>");
            }
            sb.AppendLine("</div>");

            // 3. Dual-Rank PCB SVG + 64-bit Matrix SVG
            sb.AppendLine("<div class='card'><h2>3. Sơ đồ thanh RAM 2 mặt (Rank 0 / Rank 1) &amp; Ma trận 64-bit</h2>");
            sb.AppendLine("<svg width='100%' height='220' viewBox='0 0 840 220' xmlns='http://www.w3.org/2000/svg'>");
            for (int side = 0; side < 2; side++)
            {
                int yOff = side * 110;
                sb.AppendLine(string.Format("<text x='14' y='{0}' fill='#8E97A4' font-size='11' font-weight='600' font-family='Segoe UI'>{1}</text>", yOff + 14, side == 0 ? "Mặt trước (Rank 0 — C1..C8)" : "Mặt sau (Rank 1 — Đối diện C1B..C8B)"));
                sb.AppendLine(string.Format("<rect x='10' y='{0}' width='820' height='84' rx='2' fill='#16261E' stroke='#2E523F' stroke-width='1.5'/>", yOff + 20));
                for (int i = 0; i < 8; i++)
                {
                    long cnt = diag.LaneErrorCounts[i];
                    bool suspect = cnt > 0 && (side == 1 || (sticks != null && sticks.Count > 1));
                    string fill = cnt > 0 ? (suspect ? "#2E2412" : "#2D1416") : "#1B1E24";
                    string stroke = cnt > 0 ? (suspect ? "#E3B341" : "#E84D4A") : "#304A3D";
                    int x = 30 + i * 98;
                    sb.AppendLine(string.Format("<rect x='{0}' y='{1}' width='86' height='58' rx='1' fill='{2}' stroke='{3}' stroke-width='1.5'/>", x, yOff + 30, fill, stroke));
                    sb.AppendLine(string.Format("<circle cx='{0}' cy='{1}' r='2' fill='#8E97A4'/>", x + 6, yOff + 81));
                    sb.AppendLine(string.Format("<text x='{0}' y='{1}' fill='#E8ECF2' font-size='13' font-weight='bold' font-family='Consolas' text-anchor='middle'>{2}</text>", x + 43, yOff + 49, side == 0 ? "C" + (i + 1) : "C" + (i + 1) + "B"));
                    sb.AppendLine(string.Format("<text x='{0}' y='{1}' fill='#8E97A4' font-size='9.5' font-family='Consolas' text-anchor='middle'>bit {2}-{3}</text>", x + 43, yOff + 64, i * 8, i * 8 + 7));
                    sb.AppendLine(string.Format("<text x='{0}' y='{1}' fill='{2}' font-size='9.5' font-family='Consolas' text-anchor='middle'>{3}</text>", x + 43, yOff + 79, cnt > 0 ? (suspect ? "#E3B341" : "#E84D4A") : "#4AC26B", cnt > 0 ? cnt + " lỗi" : "OK"));
                }
            }
            sb.AppendLine("</svg>");

            // 64-bit matrix SVG
            sb.AppendLine("<svg width='100%' height='120' viewBox='0 0 840 120' xmlns='http://www.w3.org/2000/svg' style='margin-top:8px'>");
            for (int bit = 0; bit < 64; bit++)
            {
                int r = bit / 16; int c = bit % 16;
                int bx = 12 + c * 51; int by = 6 + r * 28;
                bool bad = ((diag.CombinedXorMask >> bit) & 1UL) != 0;
                sb.AppendLine(string.Format("<rect x='{0}' y='{1}' width='46' height='22' rx='1' fill='{2}' stroke='{3}'/>", bx, by, bad ? "#2D1416" : "#122018", bad ? "#E84D4A" : "#304A3D"));
                sb.AppendLine(string.Format("<text x='{0}' y='{1}' fill='{2}' font-size='10' font-family='Consolas' font-weight='bold' text-anchor='middle'>{3:00}</text>", bx + 23, by + 15, bad ? "#E8ECF2" : "#4AC26B", bit));
            }
            sb.AppendLine("</svg></div>");

            // 4. Bandwidth & Pointer-Chasing Latency Ladder
            sb.AppendLine("<div class='card'><h2>4. Hiệu năng: Băng thông (GB/s) &amp; Độ trễ Pointer-Chasing (L1 - L3 - DRAM)</h2>");
            if (bench != null && (bench.ReadGBps > 0 || bench.WriteGBps > 0))
            {
                sb.AppendLine("<table><tr><th>Write (AVX2/MOVNTI)</th><th>Read (64-bit)</th><th>Copy</th><th>Băng thông lý thuyết (SMBIOS)</th></tr>");
                sb.AppendLine(string.Format("<tr><td class='num'><b>{0:0.00} GB/s</b></td><td class='num'><b>{1:0.00} GB/s</b></td><td class='num'><b>{2:0.00} GB/s</b></td><td class='num'>~{3:0.0} GB/s</td></tr></table>",
                    bench.WriteGBps, bench.ReadGBps, bench.CopyGBps, bench.TheoreticalGBps));
            }
            if (latencyPts != null && latencyPts.Count > 0)
            {
                double maxNs = Math.Max(10.0, latencyPts.Max(p => p.LatencyNs));
                sb.AppendLine("<svg width='100%' height='165' viewBox='0 0 840 165' xmlns='http://www.w3.org/2000/svg' style='margin-top:12px'>");
                sb.AppendLine("<rect x='0' y='0' width='840' height='165' fill='#0F1114' stroke='#303540' rx='2'/>");
                int bw = 82, gap = 18;
                for (int i = 0; i < latencyPts.Count; i++)
                {
                    var pt = latencyPts[i];
                    int h = Math.Max(8, (int)((pt.LatencyNs / maxNs) * 98.0));
                    int x = 24 + i * (bw + gap);
                    int y = 124 - h;
                    string col = pt.TierHint == "L1 Cache" ? "#7DAEF8" : (pt.TierHint == "L2 Cache" ? "#4A80C4" : (pt.TierHint == "L3 Cache" ? "#E3B341" : "#4AC26B"));
                    sb.AppendLine(string.Format("<rect x='{0}' y='{1}' width='{2}' height='{3}' rx='0' fill='{4}'/>", x, y, bw, h, col));
                    sb.AppendLine(string.Format("<text x='{0}' y='{1}' fill='#E8ECF2' font-size='11' font-family='Consolas' font-weight='bold' text-anchor='middle'>{2:0.00}ns</text>", x + bw / 2, y - 5, pt.LatencyNs));
                    sb.AppendLine(string.Format("<text x='{0}' y='140' fill='#8E97A4' font-size='10.5' font-family='Consolas' text-anchor='middle'>{1}</text>", x + bw / 2, pt.Label));
                    sb.AppendLine(string.Format("<text x='{0}' y='155' fill='{1}' font-size='9.5' font-family='Segoe UI' font-weight='600' text-anchor='middle'>{2}</text>", x + bw / 2, col, pt.TierHint));
                }
                sb.AppendLine("</svg>");
            }
            sb.AppendLine("</div>");

            // 5. SMBIOS Type 17
            sb.AppendLine("<div class='card'><h2>5. Thông số phần cứng RAM (SMBIOS Type 17)</h2>");
            if (sticks != null && sticks.Count > 0)
            {
                sb.AppendLine("<table><tr><th>Khe cắm</th><th>Bank</th><th>Dung lượng</th><th>Loại</th><th>Tốc độ</th><th>Hãng</th><th>Mã linh kiện</th><th>Width (Data/Total)</th><th>ECC</th></tr>");
                foreach (var s in sticks)
                    sb.AppendLine(string.Format("<tr><td>{0}</td><td>{1}</td><td>{2} MB</td><td>{3}</td><td>{4} MT/s</td><td>{5}</td><td>{6}</td><td>{7}/{8} bit</td><td>{9}</td></tr>",
                        System.Net.WebUtility.HtmlEncode(s.DeviceLocator), System.Net.WebUtility.HtmlEncode(s.BankLocator ?? ""), s.CapacityMB, s.MemoryType, s.SpeedMHz,
                        System.Net.WebUtility.HtmlEncode(s.Manufacturer), System.Net.WebUtility.HtmlEncode(s.PartNumber), s.DataWidth, s.TotalWidth, s.HasEcc ? "Có" : "Không"));
                sb.AppendLine("</table>");
            }
            else sb.AppendLine("<p>Không đọc được bảng SMBIOS Type 17.</p>");
            sb.AppendLine("</div>");

            // 6. WHEA / ECC + BSOD Minidump
            sb.AppendLine("<div class='card'><h2>6. Nhật ký lỗi phần cứng Windows (WHEA-Logger / ECC &amp; BSOD Minidump)</h2>");
            if (whea == null)
                sb.AppendLine("<p>Chưa quét WHEA.</p>");
            else if (!string.IsNullOrEmpty(whea.ReadError))
                sb.AppendLine("<p class='warn'>Không đọc được Event Log: " + System.Net.WebUtility.HtmlEncode(whea.ReadError) + "</p>");
            else if (whea.TotalEvents == 0)
                sb.AppendLine("<p class='ok'>0 sự kiện lỗi phần cứng WHEA/ECC trong thời gian kiểm tra.</p>");
            else
            {
                sb.AppendLine(string.Format("<p class='err'>Phát hiện {0} sự kiện WHEA ({1} đã tự sửa, {2} KHÔNG sửa được):</p>", whea.TotalEvents, whea.CorrectedEvents, whea.UncorrectedEvents));
                sb.AppendLine("<pre>" + System.Net.WebUtility.HtmlEncode(string.Join("\n", whea.RecentMessages)) + "</pre>");
            }
            if (bsodReport != null)
            {
                sb.AppendLine("<h3>Lịch sử BSOD Minidump (30 ngày)</h3>");
                sb.AppendLine("<p class='" + (bsodReport.RamRelatedCount > 0 ? "err" : "ok") + "'>" + System.Net.WebUtility.HtmlEncode(bsodReport.Summary) + "</p>");
                if (bsodReport.Entries != null && bsodReport.Entries.Count > 0)
                {
                    sb.AppendLine("<table><tr><th>Thời gian</th><th>Mã BugCheck</th><th>Tên lỗi</th><th>Nghi RAM</th><th>Nguồn</th><th>Nhận định</th></tr>");
                    foreach (var be in bsodReport.Entries)
                        sb.AppendLine(string.Format("<tr><td>{0:dd/MM HH:mm}</td><td><code>{1}</code></td><td><b>{2}</b></td><td class='{3}'>{4}</td><td>{5}</td><td>{6}</td></tr>",
                            be.Time, be.CodeHex, System.Net.WebUtility.HtmlEncode(be.Name), be.IsRamLikely ? "err" : "warn",
                            be.IsRamLikely ? "Rất cao" : "Khác", System.Net.WebUtility.HtmlEncode(be.Source), System.Net.WebUtility.HtmlEncode(be.Hint)));
                    sb.AppendLine("</table>");
                }
            }
            sb.AppendLine("</div>");

            // 7. Error Table
            if (errors != null && errors.Count > 0)
            {
                sb.AppendLine("<div class='card'><h2>7. Danh sách địa chỉ lỗi chi tiết (tối đa 300 dòng)</h2>");
                sb.AppendLine("<table><tr><th>Thời gian</th><th>Bài test</th><th>Địa chỉ ảo</th><th>Địa chỉ vật lý (AWE)</th><th>Kỳ vọng</th><th>Thực tế</th><th>XOR</th><th>Hướng lật</th><th>Bit</th><th>Chip</th></tr>");
                foreach (var e in errors.Take(300))
                    sb.AppendLine(string.Format("<tr><td class='num'>{0:HH:mm:ss}</td><td>{1}</td><td class='num'>0x{2:X16}</td><td class='num'>{3}</td><td class='num'>0x{4:X16}</td><td class='num'>0x{5:X16}</td><td class='num'>0x{6:X16}</td><td>{7}</td><td class='num'>{8}</td><td><b>{9}</b></td></tr>",
                        e.Timestamp, System.Net.WebUtility.HtmlEncode(e.PatternName), e.VirtualAddress,
                        e.HasPhysicalAddress ? "0x" + e.PhysicalAddress.ToString("X12") : "N/A",
                        e.Expected, e.Actual, e.XorMask, System.Net.WebUtility.HtmlEncode(e.FlipDirection), e.FaultyBitsText, e.FaultyLanesText));
                sb.AppendLine("</table></div>");
            }

            sb.AppendLine("</body></html>");
            File.WriteAllText(fullPath, sb.ToString(), Encoding.UTF8);
            return fullPath;
        }
    }
}
