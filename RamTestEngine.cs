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
        Quick,    // Nhanh: 4 bài (OwnAddr, March C-, Checkerboard, Random)
        Standard, // Chuẩn: 7 bài
        Deep,     // Sâu: Đủ 12 bài (+Rowhammer CLFLUSH, Modulo-20, IMC Math, Bit Fade)
        Extreme   // Cực hạn: Chạy liên tục 12 bài ép nhiệt tới khi bấm Dừng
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
    }

    public class RamTestEngine
    {
        private readonly ConcurrentQueue<RamErrorRecord> _errors = new ConcurrentQueue<RamErrorRecord>();
        private readonly ConcurrentDictionary<ulong, byte> _faultyPhysicalPages = new ConcurrentDictionary<ulong, byte>();
        private readonly List<PatternRunResult> _patternResults = new List<PatternRunResult>();
        private long _totalErrors;
        private long _bytesProcessed;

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

        private void Log(string msg)
        {
            var h = OnLog;
            if (h != null) h(string.Format("[{0:HH:mm:ss}] {1}", DateTime.Now, msg));
        }

        private void RecordError(string pattern, AllocatedMemoryBlock block, ulong virtualAddr, ulong expected, ulong actual)
        {
            Interlocked.Increment(ref _totalErrors);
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
        }

        public List<string> GetPatternsForMode(TestMode mode)
        {
            switch (mode)
            {
                case TestMode.Quick:
                    return new List<string> {
                        "Own Address (CLFLUSH)",
                        "March C- (6 pha bán dẫn)",
                        "Checkerboard (MOVNTI+CLFLUSH)",
                        "Random 64-bit"
                    };
                case TestMode.Standard:
                    return new List<string> {
                        "Own Address (CLFLUSH)",
                        "March C- (6 pha bán dẫn)",
                        "Solid Bits (MOVNTI+CLFLUSH)",
                        "Checkerboard (MOVNTI+CLFLUSH)",
                        "Moving Inversions 64-bit (CLFLUSH)",
                        "Random 64-bit",
                        "Rowhammer CLFLUSH (Double-Sided)"
                    };
                default:
                    return new List<string> {
                        "Own Address (CLFLUSH)",
                        "March C- (6 pha bán dẫn)",
                        "Solid Bits (MOVNTI+CLFLUSH)",
                        "Checkerboard (MOVNTI+CLFLUSH)",
                        "Walking Ones/Zeros",
                        "Moving Inversions 64-bit (CLFLUSH)",
                        "Random 64-bit",
                        "Block Move",
                        "Modulo-20 (Nhiễu ô nhớ)",
                        "Rowhammer CLFLUSH (Double-Sided)",
                        "IMC Math / Butterfly Stress",
                        "Bit Fade (Rò điện tích • CLFLUSH)"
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
            LastAverageSpeedMBps = 0;
            LastReclaimedMB = 0;
            LastActualTestedMB = 0;
            LastCoveragePercent = 0;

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
                        FlightRecorder.UpdateRunState(caseId, actualMB, currentPass, currentPattern, Interlocked.Read(ref _totalErrors));
                        long errorsBefore = Interlocked.Read(ref _totalErrors);
                        Stopwatch patSw = Stopwatch.StartNew();

                        Task[] tasks = new Task[blocks.Count];
                        for (int t = 0; t < blocks.Count; t++)
                        {
                            int tid = t;
                            AllocatedMemoryBlock blk = blocks[tid];
                            tasks[t] = Task.Run(() =>
                            {
                                RunPatternOnBlock(blk, currentPattern, (ulong)(pass * 131 + tid * 17), ct);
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
                    }
                }

                sw.Stop();
                Log(ct.IsCancellationRequested
                    ? "Bài test đã dừng theo yêu cầu."
                    : string.Format("Hoàn thành trong {0:hh\\:mm\\:ss}. Tổng số lỗi: {1}.", sw.Elapsed, Interlocked.Read(ref _totalErrors)));

                return !ct.IsCancellationRequested;
            }
            finally
            {
                FlightRecorder.MarkCleanExit();
                foreach (var blk in blocks) blk.Dispose();
            }
        }

        private unsafe void RunPatternOnBlock(AllocatedMemoryBlock blk, string pattern, ulong seed, CancellationToken ct)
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
                // Industrial 6-phase March C-: ↑(w0); ↑(r0,w1); ↑(r1,w0); ↓(r0,w1); ↓(r1,w0); ↑(r0)
                const ulong z = 0x0000000000000000UL;
                const ulong o = 0xFFFFFFFFFFFFFFFFUL;
                NativeMemoryOps.NonTemporalFill64(blk.BaseAddress, count, z);
                Interlocked.Add(ref _bytesProcessed, (long)byteLength);
                if (ct.IsCancellationRequested) return;

                // ↑(r0, w1)
                for (ulong i = 0; i < count; i++)
                {
                    if ((i & 0xFFFFFUL) == 0) { if (ct.IsCancellationRequested) return; Interlocked.Add(ref _bytesProcessed, (long)(reportStride * 8UL)); }
                    ulong v = ptr[i]; if (v != z) RecordError(pattern, blk, (ulong)(ptr + i), z, v);
                    ptr[i] = o;
                }
                NativeMemoryOps.FlushCacheRange(blk.BaseAddress, byteLength);

                // ↑(r1, w0)
                for (ulong i = 0; i < count; i++)
                {
                    if ((i & 0xFFFFFUL) == 0) { if (ct.IsCancellationRequested) return; Interlocked.Add(ref _bytesProcessed, (long)(reportStride * 8UL)); }
                    ulong v = ptr[i]; if (v != o) RecordError(pattern, blk, (ulong)(ptr + i), o, v);
                    ptr[i] = z;
                }
                NativeMemoryOps.FlushCacheRange(blk.BaseAddress, byteLength);

                // ↓(r0, w1)
                for (long i = (long)count - 1; i >= 0; i--)
                {
                    if ((i & 0xFFFFF) == 0) { if (ct.IsCancellationRequested) return; Interlocked.Add(ref _bytesProcessed, (long)(reportStride * 8UL)); }
                    ulong v = ptr[i]; if (v != z) RecordError(pattern, blk, (ulong)(ptr + i), z, v);
                    ptr[i] = o;
                }
                NativeMemoryOps.FlushCacheRange(blk.BaseAddress, byteLength);

                // ↓(r1, w0)
                for (long i = (long)count - 1; i >= 0; i--)
                {
                    if ((i & 0xFFFFF) == 0) { if (ct.IsCancellationRequested) return; Interlocked.Add(ref _bytesProcessed, (long)(reportStride * 8UL)); }
                    ulong v = ptr[i]; if (v != o) RecordError(pattern, blk, (ulong)(ptr + i), o, v);
                    ptr[i] = z;
                }
                NativeMemoryOps.FlushCacheRange(blk.BaseAddress, byteLength);

                // ↑(r0)
                for (ulong i = 0; i < count; i++)
                {
                    if ((i & 0xFFFFFUL) == 0) { if (ct.IsCancellationRequested) return; Interlocked.Add(ref _bytesProcessed, (long)(reportStride * 8UL)); }
                    ulong v = ptr[i]; if (v != z) RecordError(pattern, blk, (ulong)(ptr + i), z, v);
                }
            }
            else if (pattern.StartsWith("Rowhammer"))
            {
                // Double-sided hammering across 128KB strides using native CLFLUSH + MFENCE
                const ulong victimPattern = 0x5555555555555555UL;
                NativeMemoryOps.NonTemporalFill64(blk.BaseAddress, count, victimPattern);
                NativeMemoryOps.FlushCacheRange(blk.BaseAddress, byteLength);

                ulong strideBytes = 128UL * 1024UL; // 128 KB typical DRAM row bank spacing
                int samples = (int)Math.Min(48UL, byteLength / (strideBytes * 3UL));
                if (samples < 1) samples = 1;

                for (int s = 0; s < samples && !ct.IsCancellationRequested; s++)
                {
                    ulong baseOff = (ulong)s * strideBytes * 2UL;
                    if (baseOff + strideBytes * 2UL >= byteLength) break;
                    IntPtr aggA = IntPtr.Add(blk.BaseAddress, (int)baseOff);
                    IntPtr aggB = IntPtr.Add(blk.BaseAddress, (int)(baseOff + strideBytes * 2UL));
                    NativeMemoryOps.HammerRowPair(aggA, aggB, 60000UL);
                    Interlocked.Add(ref _bytesProcessed, (long)(strideBytes * 2UL));
                }

                NativeMemoryOps.FlushCacheRange(blk.BaseAddress, byteLength);
                for (ulong i = 0; i < count; i++)
                {
                    if ((i & 0xFFFFFUL) == 0) { if (ct.IsCancellationRequested) return; Interlocked.Add(ref _bytesProcessed, (long)(reportStride * 8UL)); }
                    ulong actual = ptr[i];
                    if (actual != victimPattern) RecordError(pattern, blk, (ulong)(ptr + i), victimPattern, actual);
                }
            }
            else if (pattern.StartsWith("IMC Math"))
            {
                // Simultaneous CPU/FPU + Butterfly memory transform stress (y-cruncher style IMC heat)
                double* dptr = (double*)blk.BaseAddress.ToPointer();
                ulong half = count / 2UL;
                for (ulong i = 0; i < half; i++)
                {
                    if ((i & 0xFFFFFUL) == 0) { if (ct.IsCancellationRequested) return; Interlocked.Add(ref _bytesProcessed, (long)(reportStride * 8UL)); }
                    double v = (double)(i & 1023UL) * 1.0009765625 + (double)(seed & 63UL);
                    dptr[i] = v;
                    dptr[half + i] = v * 2.0 + 1.5;
                }
                NativeMemoryOps.FlushCacheRange(blk.BaseAddress, byteLength);
                for (ulong i = 0; i < half; i++)
                {
                    if ((i & 0xFFFFFUL) == 0) { if (ct.IsCancellationRequested) return; Interlocked.Add(ref _bytesProcessed, (long)(reportStride * 8UL)); }
                    double v = (double)(i & 1023UL) * 1.0009765625 + (double)(seed & 63UL);
                    double exp2 = v * 2.0 + 1.5;
                    if (dptr[i] != v) RecordError(pattern, blk, (ulong)(dptr + i), (ulong)BitConverter.DoubleToInt64Bits(v), (ulong)BitConverter.DoubleToInt64Bits(dptr[i]));
                    if (dptr[half + i] != exp2) RecordError(pattern, blk, (ulong)(dptr + half + i), (ulong)BitConverter.DoubleToInt64Bits(exp2), (ulong)BitConverter.DoubleToInt64Bits(dptr[half + i]));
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
            else if (pattern.StartsWith("Bit Fade"))
            {
                const ulong fadeVal = 0xFFFFFFFFFFFFFFFFUL;
                NativeMemoryOps.NonTemporalFill64(blk.BaseAddress, count, fadeVal);
                NativeMemoryOps.FlushCacheRange(blk.BaseAddress, byteLength);
                Interlocked.Add(ref _bytesProcessed, (long)byteLength);
                for (int s = 0; s < 30 && !ct.IsCancellationRequested; s++) Thread.Sleep(100);
                for (ulong i = 0; i < count; i++)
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
                Log("[DEMO] Kịch bản 1: Lỗi 1 chip C1 (2 mặt Rank 0/1) với địa chỉ vật lý AWE.");
                for (int i = 0; i < 6; i++)
                    addDemo("Own Address (Demo C1)", baseVa + (ulong)(i * 4096), basePa + (ulong)(i * 4096), 0xAAAAAAAAAAAAAAAAUL, 0xAAAAAAAAAAAAAAAAUL ^ (1UL << (i % 4)));
            }
            else if (scenario == 1)
            {
                Log("[DEMO] Kịch bản 2: Lỗi Stuck-at-1 đơn lẻ tại Bit 18 (Chip C3).");
                for (int i = 0; i < 6; i++)
                    addDemo("March C- (Demo Bit 18)", baseVa + (ulong)(i * 4096), basePa + (ulong)(i * 4096), 0x0000000000000000UL, 1UL << 18);
            }
            else
            {
                Log("[DEMO] Kịch bản 3: Lỗi rải toàn bộ 8 chip (Chân vàng bẩn / XMP / IMC).");
                for (int lane = 0; lane < 8; lane++)
                    addDemo("Rowhammer/Random (Demo XMP)", baseVa + (ulong)(lane * 4096), basePa + (ulong)(lane * 4096), 0xF0F0F0F0F0F0F0F0UL, 0xF0F0F0F0F0F0F0F0UL ^ (1UL << (lane * 8 + 2)));
            }
        }

        public FaultDiagnosis AnalyzeErrors(WheaErrorSummary whea, int stickCount)
        {
            var diag = new FaultDiagnosis();
            var list = _errors.ToArray();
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

            if (diag.TotalErrors == 0 && (whea == null || whea.TotalEvents == 0))
            {
                diag.HealthScore = 100;
                diag.FaultClassification = "Hoàn hảo (0 lỗi)";
                diag.Verdict = "KẾT QUẢ: KHÔNG PHÁT HIỆN LỖI RAM trên vùng đã kiểm tra (Điểm sức khỏe: 100/100).";
                return diag;
            }

            if (diag.TotalErrors == 0 && whea != null && whea.TotalEvents > 0)
            {
                diag.HealthScore = whea.UncorrectedEvents > 0 ? 35 : 70;
                diag.FaultClassification = "Lỗi ECC/WHEA ẩn";
                diag.Verdict = string.Format("KẾT QUẢ: Phần mềm không thấy lỗi nhưng phần cứng ECC/WHEA ghi nhận {0} sự kiện ({1} không sửa được).", whea.TotalEvents, whea.UncorrectedEvents);
                diag.Recommendations.Add("• Kiểm tra lại thanh RAM ECC trong Event Viewer (WHEA-Logger) và thay thanh báo lỗi sớm.");
                return diag;
            }

            int faultyBits = 0;
            for (int b = 0; b < 64; b++) if (((diag.CombinedXorMask >> b) & 1UL) != 0) faultyBits++;
            int faultyLanes = diag.LaneErrorCounts.Count(c => c > 0);
            string flipType = (z2o > 0 && o2z == 0) ? "Stuck-at-1 (0→1)" : ((o2z > 0 && z2o == 0) ? "Stuck-at-0 (1→0)" : "Lật bit hỗn hợp (0↔1)");

            diag.HealthScore = Math.Max(5, 80 - (int)Math.Min(50, diag.TotalErrors * 3) - faultyLanes * 5);
            diag.Verdict = string.Format("KẾT QUẢ: PHÁT HIỆN {0} LỖI ({1} địa chỉ) • Dạng lỗi: {2} • Điểm: {3}/100.", diag.TotalErrors, diag.UniqueAddresses, flipType, diag.HealthScore);

            if (faultyBits == 1)
            {
                diag.FaultClassification = "Lỗi 1 bit đơn lẻ (" + flipType + ")";
                diag.Details.Add("• Phân loại: Hỏng đúng 1 cell/đường bit duy nhất (" + flipType + ").");
                diag.Recommendations.Add("• Nếu là RAM thanh tháo rời: thay đúng chip thuộc lane bị tô đỏ (dùng tab 'Dò mặt lỗi' nếu là RAM 2 mặt).");
                diag.Recommendations.Add("• Nếu là RAM hàn onboard laptop: vào tab 'Cứu RAM Onboard' để khóa vĩnh viễn trang nhớ lỗi bằng Windows BadMemoryList!");
            }
            else if (faultyLanes == 1)
            {
                diag.FaultClassification = "Lỗi cục bộ 1 chip nhớ (1 byte lane)";
                diag.Details.Add("• Phân loại: Lỗi gói gọn trong 1 lane 8-bit -> nghi ngờ hỏng đúng 1 chip IC (hoặc cặp DQ trước/sau).");
                diag.Recommendations.Add("• Dùng tab 'Dò mặt lỗi' kết hợp khò ~60°C / xịt lạnh để xác định chip mặt trước hay mặt sau trước khi nhấc chip.");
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
                diag.Recommendations.Add("• Tháo từng thanh test riêng lẻ để loại trừ lỗi xen kẽ kênh.");
            }

            if (stickCount > 1)
                diag.Details.Add(string.Format("• Lưu ý đa kênh: Máy đang lắp {0} kênh/thanh RAM xen kẽ. Hãy test TỪNG THANH một để chốt chính xác thanh lỗi.", stickCount));

            for (int lane = 0; lane < 8; lane++)
                if (diag.LaneErrorCounts[lane] > 0)
                    diag.Details.Add(string.Format("  - Chip/Lane C{0} (bit {1}..{2}): {3} lỗi", lane + 1, lane * 8, lane * 8 + 7, diag.LaneErrorCounts[lane]));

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
            TestHistoryEntry previousRun = null)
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
            sb.AppendLine("body{font-family:Segoe UI,Arial,sans-serif;background:#0b1120;color:#e2e8f0;margin:24px;line-height:1.5}");
            sb.AppendLine(".card{background:#172136;border-radius:12px;padding:18px;margin-bottom:16px;border:1px solid #2a3958}");
            sb.AppendLine(".grid{display:grid;grid-template-columns:repeat(4,1fr);gap:12px;margin-bottom:16px}");
            sb.AppendLine(".kpi{background:#0f172a;border:1px solid #2a3958;border-radius:10px;padding:12px}");
            sb.AppendLine(".kpi small{color:#94a3b8;display:block;font-size:11px;text-transform:uppercase} .kpi b{font-size:20px;color:#38bdf8}");
            sb.AppendLine("h1,h2,h3{color:#38bdf8;margin-top:0} table{width:100%;border-collapse:collapse;margin-top:8px}");
            sb.AppendLine("th,td{border:1px solid #2a3958;padding:7px 9px;text-align:left;font-size:12.5px} th{background:#0f172a;color:#94a3b8}");
            sb.AppendLine(".ok{color:#34d399;font-weight:bold} .err{color:#f87171;font-weight:bold} .warn{color:#fbbf24;font-weight:bold}");
            sb.AppendLine("pre{background:#0f172a;border:1px solid #2a3958;padding:12px;border-radius:8px;overflow:auto;color:#34d399;font-size:12px}");
            sb.AppendLine(".btn{background:#38bdf8;color:#0f172a;border:none;padding:9px 18px;border-radius:8px;font-weight:bold;cursor:pointer;float:right}");
            sb.AppendLine("@media print{.btn{display:none} body{background:#fff;color:#000} .card,.kpi,pre{background:#fff;border:1px solid #cbd5e1;color:#000} th{background:#f1f5f9;color:#0f172a}}");
            sb.AppendLine("</style></head><body>");

            sb.AppendLine("<button class='btn' onclick='window.print()'>In / Lưu PDF</button>");
            sb.AppendLine(string.Format("<h1>Báo cáo chẩn đoán RAM toàn diện — RamTest Pro v{0}</h1>", Updater.CurrentVersion));
            sb.AppendLine(string.Format("<p>{0}Ngày xuất: <b>{1:dd/MM/yyyy HH:mm:ss}</b> • Máy: <b>{2}</b> • CPU: <b>{3}</b> ({4} luồng) • OS: <b>{5}</b></p>",
                string.IsNullOrWhiteSpace(caseId) ? "" : ("Mã ca: <b>" + System.Net.WebUtility.HtmlEncode(caseId) + "</b> • "),
                DateTime.Now,
                System.Net.WebUtility.HtmlEncode(machine != null ? machine.MachineName : Environment.MachineName),
                System.Net.WebUtility.HtmlEncode(machine != null ? machine.CpuName : ""),
                machine != null ? machine.LogicalProcessors : Environment.ProcessorCount,
                System.Net.WebUtility.HtmlEncode(machine != null ? machine.OsVersion : "")));

            // KPI Row
            sb.AppendLine("<div class='grid'>");
            sb.AppendLine(string.Format("<div class='kpi'><small>Điểm sức khỏe RAM</small><b style='color:{0}'>{1} / 100</b></div>", diag.HealthScore >= 90 ? "#34d399" : (diag.HealthScore >= 60 ? "#fbbf24" : "#f87171"), diag.HealthScore));
            sb.AppendLine(string.Format("<div class='kpi'><small>Độ phủ RAM vật lý</small><b>{0} MB ({1:0.0}%)</b><small>Tổng {2:0.##} GB{3}</small></div>",
                testedMB, covPct, mem.TotalGB, reclaimedMB > 0 ? (" • Thu hồi Standby +" + reclaimedMB + " MB") : ""));
            sb.AppendLine(string.Format("<div class='kpi'><small>Tốc độ trung bình / Thời gian</small><b>{0:0.0} MB/s</b><small>Thời lượng: {1:hh\\:mm\\:ss}</small></div>", avgSpeedMBps, elapsed));
            sb.AppendLine(string.Format("<div class='kpi'><small>Tổng lỗi / WHEA-ECC</small><b style='color:{0}'>{1} / {2}</b><small>{3} • {4}</small></div>",
                (diag.TotalErrors == 0 && (whea == null || whea.TotalEvents == 0)) ? "#34d399" : "#f87171",
                diag.TotalErrors, whea != null ? whea.TotalEvents : 0,
                NativeMemoryOps.IsNativeAvailable ? "MOVNTI+CLFLUSH" : "Managed",
                usedAwe ? "AWE Physical" : "VirtualAlloc"));
            sb.AppendLine("</div>");

            if (previousRun != null)
            {
                sb.AppendLine("<div class='card'><h2>Đối chiếu với lần kiểm tra trước (Trước vs Sau)</h2>");
                sb.AppendLine(string.Format("<p><b>Lần trước ({0}):</b> {1} MB ({2:0.0}%) • Lỗi: <span class='{3}'>{4}</span> (WHEA: {5}) • Điểm: <b>{6}/100</b>{7}</p>",
                    System.Net.WebUtility.HtmlEncode(previousRun.Timestamp), previousRun.TestedMB, previousRun.CoveragePct,
                    previousRun.TotalErrors == 0 ? "ok" : "err", previousRun.TotalErrors, previousRun.WheaErrors, previousRun.HealthScore,
                    string.IsNullOrEmpty(previousRun.Lanes) ? "" : (" • Chip lỗi cũ: <b>" + System.Net.WebUtility.HtmlEncode(previousRun.Lanes) + "</b>")));
                sb.AppendLine(string.Format("<p><b>Lần này:</b> {0} MB ({1:0.0}%) • Lỗi: <span class='{2}'>{3}</span> (WHEA: {4}) • Điểm: <b>{5}/100</b></p></div>",
                    testedMB, covPct, diag.TotalErrors == 0 ? "ok" : "err", diag.TotalErrors, whea != null ? whea.TotalEvents : 0, diag.HealthScore));
            }

            // 1. Verdict & Diagnosis
            sb.AppendLine("<div class='card'><h2>1. Kết luận, Phân loại lỗi & Khuyến nghị</h2>");
            sb.AppendLine(string.Format("<p class='{0}'>{1}</p>", diag.TotalErrors == 0 ? "ok" : "err", System.Net.WebUtility.HtmlEncode(diag.Verdict)));
            sb.AppendLine(string.Format("<p>Phân loại: <b>{0}</b> • Địa chỉ lỗi duy nhất: <b>{1}</b> • Trang vật lý PFN lỗi: <b>{2}</b></p>",
                System.Net.WebUtility.HtmlEncode(diag.FaultClassification), diag.UniqueAddresses, diag.FaultyPhysicalPages.Count));
            foreach (var d in diag.Details) sb.AppendLine("<p>" + System.Net.WebUtility.HtmlEncode(d) + "</p>");
            foreach (var r in diag.Recommendations) sb.AppendLine("<p class='warn'>" + System.Net.WebUtility.HtmlEncode(r) + "</p>");
            if (diag.FaultyPhysicalPages.Count > 0)
            {
                sb.AppendLine("<h3>Lệnh cách ly trang RAM hỏng (Windows BadMemoryList cho RAM Onboard)</h3>");
                sb.AppendLine("<pre>" + System.Net.WebUtility.HtmlEncode(AweMemoryManager.BuildBadMemoryScript(diag.FaultyPhysicalPages)) + "</pre>");
            }
            sb.AppendLine("</div>");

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
            sb.AppendLine("<div class='card'><h2>3. Sơ đồ thanh RAM 2 mặt (Rank 0 / Rank 1) & Ma trận 64-bit</h2>");
            sb.AppendLine("<svg width='100%' height='220' viewBox='0 0 840 220' xmlns='http://www.w3.org/2000/svg'>");
            for (int side = 0; side < 2; side++)
            {
                int yOff = side * 110;
                sb.AppendLine(string.Format("<text x='14' y='{0}' fill='#94a3b8' font-size='11' font-weight='bold'>{1}</text>", yOff + 14, side == 0 ? "Mặt trước (Rank 0 — C1 → C8)" : "Mặt sau (Rank 1 — Cặp DQ đối diện C1B → C8B)"));
                sb.AppendLine(string.Format("<rect x='10' y='{0}' width='820' height='84' rx='8' fill='#0e3026' stroke='#227858' stroke-width='2'/>", yOff + 20));
                for (int i = 0; i < 8; i++)
                {
                    long cnt = diag.LaneErrorCounts[i];
                    bool suspect = cnt > 0 && (side == 1 || (sticks != null && sticks.Count > 1));
                    string fill = cnt > 0 ? (suspect ? "#78350f" : "#7f1d1d") : "#161c26";
                    string stroke = cnt > 0 ? (suspect ? "#fbbf24" : "#f87171") : "#34d399";
                    int x = 30 + i * 98;
                    sb.AppendLine(string.Format("<rect x='{0}' y='{1}' width='86' height='58' rx='5' fill='{2}' stroke='{3}' stroke-width='2'/>", x, yOff + 30, fill, stroke));
                    sb.AppendLine(string.Format("<text x='{0}' y='{1}' fill='#fff' font-size='13' font-weight='bold' text-anchor='middle'>{2}</text>", x + 43, yOff + 50, side == 0 ? "C" + (i + 1) : "C" + (i + 1) + "B"));
                    sb.AppendLine(string.Format("<text x='{0}' y='{1}' fill='#cbd5e1' font-size='9.5' text-anchor='middle'>bit {2}-{3}</text>", x + 43, yOff + 65, i * 8, i * 8 + 7));
                    sb.AppendLine(string.Format("<text x='{0}' y='{1}' fill='{2}' font-size='9.5' text-anchor='middle'>{3}</text>", x + 43, yOff + 80, cnt > 0 ? (suspect ? "#fde047" : "#fca5a5") : "#6ee7b7", cnt > 0 ? cnt + " lỗi" : "OK"));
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
                sb.AppendLine(string.Format("<rect x='{0}' y='{1}' width='46' height='22' rx='4' fill='{2}' stroke='{3}'/>", bx, by, bad ? "#b91c1c" : "#14532d", bad ? "#f87171" : "#22c55e"));
                sb.AppendLine(string.Format("<text x='{0}' y='{1}' fill='#fff' font-size='10' font-family='Consolas' font-weight='bold' text-anchor='middle'>{2:00}</text>", bx + 23, by + 15, bit));
            }
            sb.AppendLine("</svg></div>");

            // 4. Bandwidth & Pointer-Chasing Latency Ladder
            sb.AppendLine("<div class='card'><h2>4. Hiệu năng: Băng thông (GB/s) & Độ trễ Pointer-Chasing (L1 → DRAM)</h2>");
            if (bench != null && (bench.ReadGBps > 0 || bench.WriteGBps > 0))
            {
                sb.AppendLine("<table><tr><th>Write (MOVNTI)</th><th>Read (64-bit)</th><th>Copy</th><th>Băng thông lý thuyết (SMBIOS)</th></tr>");
                sb.AppendLine(string.Format("<tr><td><b>{0:0.00} GB/s</b></td><td><b>{1:0.00} GB/s</b></td><td><b>{2:0.00} GB/s</b></td><td>~{3:0.0} GB/s</td></tr></table>",
                    bench.WriteGBps, bench.ReadGBps, bench.CopyGBps, bench.TheoreticalGBps));
            }
            if (latencyPts != null && latencyPts.Count > 0)
            {
                double maxNs = Math.Max(10.0, latencyPts.Max(p => p.LatencyNs));
                sb.AppendLine("<svg width='100%' height='165' viewBox='0 0 840 165' xmlns='http://www.w3.org/2000/svg' style='margin-top:12px'>");
                int bw = 82, gap = 18;
                for (int i = 0; i < latencyPts.Count; i++)
                {
                    var pt = latencyPts[i];
                    int h = Math.Max(8, (int)((pt.LatencyNs / maxNs) * 105.0));
                    int x = 24 + i * (bw + gap);
                    int y = 128 - h;
                    string col = pt.TierHint == "L1 Cache" ? "#38bdf8" : (pt.TierHint == "L2 Cache" ? "#3b82f6" : (pt.TierHint == "L3 Cache" ? "#fbbf24" : "#34d399"));
                    sb.AppendLine(string.Format("<rect x='{0}' y='{1}' width='{2}' height='{3}' rx='4' fill='{4}'/>", x, y, bw, h, col));
                    sb.AppendLine(string.Format("<text x='{0}' y='{1}' fill='#f1f5f9' font-size='11' font-weight='bold' text-anchor='middle'>{2:0.00}ns</text>", x + bw / 2, y - 5, pt.LatencyNs));
                    sb.AppendLine(string.Format("<text x='{0}' y='144' fill='#94a3b8' font-size='10.5' text-anchor='middle'>{1}</text>", x + bw / 2, pt.Label));
                    sb.AppendLine(string.Format("<text x='{0}' y='158' fill='{1}' font-size='9.5' font-weight='bold' text-anchor='middle'>{2}</text>", x + bw / 2, col, pt.TierHint));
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

            // 6. WHEA / ECC
            sb.AppendLine("<div class='card'><h2>6. Nhật ký lỗi phần cứng Windows (WHEA-Logger / ECC)</h2>");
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
            sb.AppendLine("</div>");

            // 7. Error Table
            if (errors != null && errors.Count > 0)
            {
                sb.AppendLine("<div class='card'><h2>7. Danh sách địa chỉ lỗi chi tiết (tối đa 300 dòng)</h2>");
                sb.AppendLine("<table><tr><th>Thời gian</th><th>Bài test</th><th>Địa chỉ ảo</th><th>Địa chỉ vật lý (AWE)</th><th>Kỳ vọng</th><th>Thực tế</th><th>XOR</th><th>Hướng lật</th><th>Bit</th><th>Chip</th></tr>");
                foreach (var e in errors.Take(300))
                    sb.AppendLine(string.Format("<tr><td>{0:HH:mm:ss}</td><td>{1}</td><td>0x{2:X16}</td><td>{3}</td><td>0x{4:X16}</td><td>0x{5:X16}</td><td>0x{6:X16}</td><td>{7}</td><td>{8}</td><td>{9}</td></tr>",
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
