using System;
using System.Runtime.InteropServices;

namespace RamTestPro
{
    /// <summary>
    /// Native x64 cache-bypass & DRAM stress kernels:
    /// - CPUID AVX2 detection
    /// - AVX2 256-bit VMOVNTDQ non-temporal saturation (with MOVNTI 64-bit fallback)
    /// - CLFLUSH + MFENCE cache eviction
    /// - Double-Sided HammerPair & Many-Sided HammerArray (TRR bypass)
    /// Enforces W^X (PAGE_READWRITE -> PAGE_EXECUTE_READ).
    /// </summary>
    public static class NativeMemoryOps
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr VirtualAlloc(IntPtr lpAddress, UIntPtr dwSize, uint flAllocationType, uint flProtect);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool VirtualProtect(IntPtr lpAddress, UIntPtr dwSize, uint flNewProtect, out uint lpflOldProtect);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool VirtualFree(IntPtr lpAddress, UIntPtr dwSize, uint dwFreeType);

        private const uint MEM_COMMIT = 0x1000;
        private const uint MEM_RESERVE = 0x2000;
        private const uint MEM_RELEASE = 0x8000;
        private const uint PAGE_READWRITE = 0x04;
        private const uint PAGE_EXECUTE_READ = 0x20;

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int CheckAvx2Delegate();

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void NtFill64Delegate(IntPtr ptr, ulong count, ulong value);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void Avx2NtFillDelegate(IntPtr ptr, ulong byteLength, ulong value);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void FlushRangeDelegate(IntPtr ptr, ulong byteLength);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void HammerPairDelegate(IntPtr addrA, IntPtr addrB, ulong iterations);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void HammerArrayDelegate(IntPtr ptrArray, ulong count, ulong iterations);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate ulong MeasurePairCyclesDelegate(IntPtr addrA, IntPtr addrB, ulong iterations);

        private static CheckAvx2Delegate _checkAvx2;
        private static NtFill64Delegate _ntFill64;
        private static Avx2NtFillDelegate _avx2NtFill;
        private static FlushRangeDelegate _flushRange;
        private static HammerPairDelegate _hammerPair;
        private static HammerArrayDelegate _hammerArray;
        private static MeasurePairCyclesDelegate _measurePairCycles;
        private static bool _initialized;

        public static bool IsNativeAvailable { get; private set; }
        public static bool HasAvx2 { get; private set; }
        public static string StatusText { get; private set; }

        static NativeMemoryOps()
        {
            Initialize();
        }

        private static void Initialize()
        {
            if (_initialized) return;
            _initialized = true;

            if (IntPtr.Size != 8)
            {
                IsNativeAvailable = false;
                StatusText = "32-bit fallback";
                return;
            }

            try
            {
                // 0) CheckAvx2(): CPUID leaf 1 (OSXSAVE+AVX) + XGETBV(0) + CPUID leaf 7 EBX.5 (AVX2)
                byte[] codeAvx2Check = new byte[] {
                    0x53,                                     // push rbx
                    0xB8, 0x01, 0x00, 0x00, 0x00,             // mov eax, 1
                    0x0F, 0xA2,                               // cpuid
                    0x81, 0xE1, 0x00, 0x00, 0x00, 0x18,       // and ecx, 0x18000000
                    0x81, 0xF9, 0x00, 0x00, 0x00, 0x18,       // cmp ecx, 0x18000000
                    0x75, 0x20,                               // jne fail (+32)
                    0x31, 0xC9,                               // xor ecx, ecx
                    0x0F, 0x01, 0xD0,                         // xgetbv
                    0x83, 0xE0, 0x06,                         // and eax, 6
                    0x83, 0xF8, 0x06,                         // cmp eax, 6
                    0x75, 0x13,                               // jne fail (+19)
                    0xB8, 0x07, 0x00, 0x00, 0x00,             // mov eax, 7
                    0x31, 0xC9,                               // xor ecx, ecx
                    0x0F, 0xA2,                               // cpuid
                    0x89, 0xD8,                               // mov eax, ebx
                    0xC1, 0xE8, 0x05,                         // shr eax, 5
                    0x83, 0xE0, 0x01,                         // and eax, 1
                    0x5B,                                     // pop rbx
                    0xC3,                                     // ret
                    0x31, 0xC0,                               // fail: xor eax, eax
                    0x5B,                                     // pop rbx
                    0xC3                                      // ret
                };

                // 1) NtFill64(rcx=ptr, rdx=count, r8=value): MOVNTI + SFENCE
                byte[] codeFill64 = new byte[] {
                    0x48, 0x85, 0xD2,
                    0x74, 0x0D,
                    0x4C, 0x0F, 0xC3, 0x01,
                    0x48, 0x83, 0xC1, 0x08,
                    0x48, 0xFF, 0xCA,
                    0x75, 0xF3,
                    0x0F, 0xAE, 0xF8,
                    0xC3
                };

                // 2) Avx2NtFill256(rcx=ptr [32B aligned], rdx=byteLength, r8=value): VMOVNTDQ + VZEROUPPER + SFENCE
                byte[] codeAvx2Fill = new byte[] {
                    0x48, 0xC1, 0xEA, 0x05,                   // shr rdx, 5 (32-byte YMM chunks)
                    0x48, 0x85, 0xD2,                         // test rdx, rdx
                    0x74, 0x17,                               // jz done (+23)
                    0xC4, 0xC1, 0xF9, 0x6E, 0xC0,             // vmovq xmm0, r8
                    0xC4, 0xE2, 0x7D, 0x59, 0xC0,             // vpbroadcastq ymm0, xmm0
                    0xC5, 0xFD, 0xE7, 0x01,                   // loop: vmovntdq [rcx], ymm0
                    0x48, 0x83, 0xC1, 0x20,                   // add rcx, 32
                    0x48, 0xFF, 0xCA,                         // dec rdx
                    0x75, 0xF3,                               // jnz loop (-13)
                    0xC5, 0xF8, 0x77,                         // done: vzeroupper
                    0x0F, 0xAE, 0xF8,                         // sfence
                    0xC3                                      // ret
                };

                // 3) FlushRange(rcx=ptr, rdx=byteLength): CLFLUSH + MFENCE
                byte[] codeFlush = new byte[] {
                    0x48, 0xC1, 0xEA, 0x06,
                    0x48, 0x85, 0xD2,
                    0x74, 0x0C,
                    0x0F, 0xAE, 0x39,
                    0x48, 0x83, 0xC1, 0x40,
                    0x48, 0xFF, 0xCA,
                    0x75, 0xF4,
                    0x0F, 0xAE, 0xF0,
                    0xC3
                };

                // 4) HammerPair(rcx=addrA, rdx=addrB, r8=iterations)
                byte[] codeHammerPair = new byte[] {
                    0x4D, 0x85, 0xC0,
                    0x74, 0x12,
                    0x8B, 0x01,
                    0x8B, 0x02,
                    0x0F, 0xAE, 0x39,
                    0x0F, 0xAE, 0x3A,
                    0x0F, 0xAE, 0xF0,
                    0x49, 0xFF, 0xC8,
                    0x75, 0xEE,
                    0xC3
                };

                // 5) HammerArray(rcx=void** ptrs, rdx=count, r8=iterations): Many-Sided Rowhammer TRR bypass
                byte[] codeHammerArray = new byte[] {
                    0x48, 0x85, 0xD2,                         // test rdx, rdx
                    0x74, 0x22,                               // jz ret (+34)
                    0x4D, 0x85, 0xC0,                         // test r8, r8
                    0x74, 0x1D,                               // jz ret (+29)
                    0x4D, 0x31, 0xC9,                         // outer: xor r9, r9
                    0x4A, 0x8B, 0x04, 0xC9,                   // inner: mov rax, [rcx + r9*8]
                    0x44, 0x8B, 0x10,                         // mov r10d, [rax]
                    0x0F, 0xAE, 0x38,                         // clflush [rax]
                    0x49, 0xFF, 0xC1,                         // inc r9
                    0x49, 0x39, 0xD1,                         // cmp r9, rdx
                    0x72, 0xEE,                               // jb inner (-18)
                    0x0F, 0xAE, 0xF0,                         // mfence
                    0x49, 0xFF, 0xC8,                         // dec r8
                    0x75, 0xE3,                               // jnz outer (-29)
                    0xC3                                      // ret
                };

                // 6) MeasurePairCycles(rcx=addrA, rdx=addrB, r8=iterations): RDTSC + CLFLUSH + MFENCE row-conflict probe
                byte[] codeMeasurePair = new byte[] {
                    0x49, 0x89, 0xC9,                         // mov r9, rcx
                    0x49, 0x89, 0xD2,                         // mov r10, rdx
                    0x4D, 0x85, 0xC0,                         // test r8, r8
                    0x74, 0x35,                               // jz +53
                    0x0F, 0xAE, 0xF0,                         // mfence
                    0x0F, 0x31,                               // rdtsc
                    0x48, 0xC1, 0xE2, 0x20,                   // shl rdx, 32
                    0x48, 0x09, 0xD0,                         // or rax, rdx
                    0x49, 0x89, 0xC3,                         // mov r11, rax
                    0x41, 0x8B, 0x01,                         // mov eax, [r9]
                    0x41, 0x8B, 0x02,                         // mov eax, [r10]
                    0x41, 0x0F, 0xAE, 0x39,                   // clflush [r9]
                    0x41, 0x0F, 0xAE, 0x3A,                   // clflush [r10]
                    0x0F, 0xAE, 0xF0,                         // mfence
                    0x49, 0xFF, 0xC8,                         // dec r8
                    0x75, 0xEA,                               // jnz -22
                    0x0F, 0xAE, 0xF0,                         // mfence
                    0x0F, 0x31,                               // rdtsc
                    0x48, 0xC1, 0xE2, 0x20,                   // shl rdx, 32
                    0x48, 0x09, 0xD0,                         // or rax, rdx
                    0x4C, 0x29, 0xD8,                         // sub rax, r11
                    0xC3,                                     // ret
                    0x31, 0xC0,                               // xor eax, eax
                    0xC3                                      // ret
                };

                IntPtr page = VirtualAlloc(IntPtr.Zero, (UIntPtr)4096, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
                if (page == IntPtr.Zero)
                {
                    IsNativeAvailable = false;
                    StatusText = "Fallback (VirtualAlloc failed)";
                    return;
                }

                IntPtr pAvxCheck = page;
                IntPtr pFill64 = IntPtr.Add(page, 128);
                IntPtr pAvxFill = IntPtr.Add(page, 256);
                IntPtr pFlush = IntPtr.Add(page, 384);
                IntPtr pHammer2 = IntPtr.Add(page, 512);
                IntPtr pHammerN = IntPtr.Add(page, 640);
                IntPtr pMeas = IntPtr.Add(page, 768);

                Marshal.Copy(codeAvx2Check, 0, pAvxCheck, codeAvx2Check.Length);
                Marshal.Copy(codeFill64, 0, pFill64, codeFill64.Length);
                Marshal.Copy(codeAvx2Fill, 0, pAvxFill, codeAvx2Fill.Length);
                Marshal.Copy(codeFlush, 0, pFlush, codeFlush.Length);
                Marshal.Copy(codeHammerPair, 0, pHammer2, codeHammerPair.Length);
                Marshal.Copy(codeHammerArray, 0, pHammerN, codeHammerArray.Length);
                Marshal.Copy(codeMeasurePair, 0, pMeas, codeMeasurePair.Length);

                uint oldProt;
                if (!VirtualProtect(page, (UIntPtr)4096, PAGE_EXECUTE_READ, out oldProt))
                {
                    IsNativeAvailable = false;
                    StatusText = "Fallback (W^X policy)";
                    return;
                }

                _checkAvx2 = (CheckAvx2Delegate)Marshal.GetDelegateForFunctionPointer(pAvxCheck, typeof(CheckAvx2Delegate));
                _ntFill64 = (NtFill64Delegate)Marshal.GetDelegateForFunctionPointer(pFill64, typeof(NtFill64Delegate));
                _avx2NtFill = (Avx2NtFillDelegate)Marshal.GetDelegateForFunctionPointer(pAvxFill, typeof(Avx2NtFillDelegate));
                _flushRange = (FlushRangeDelegate)Marshal.GetDelegateForFunctionPointer(pFlush, typeof(FlushRangeDelegate));
                _hammerPair = (HammerPairDelegate)Marshal.GetDelegateForFunctionPointer(pHammer2, typeof(HammerPairDelegate));
                _hammerArray = (HammerArrayDelegate)Marshal.GetDelegateForFunctionPointer(pHammerN, typeof(HammerArrayDelegate));
                _measurePairCycles = (MeasurePairCyclesDelegate)Marshal.GetDelegateForFunctionPointer(pMeas, typeof(MeasurePairCyclesDelegate));

                HasAvx2 = (_checkAvx2() == 1);
                IsNativeAvailable = true;
                StatusText = HasAvx2 ? "x64 AVX2 (VMOVNTDQ + CLFLUSH + MFENCE)" : "x64 Native (MOVNTI + CLFLUSH + MFENCE)";
            }
            catch (Exception ex)
            {
                IsNativeAvailable = false;
                HasAvx2 = false;
                StatusText = "Fallback (" + ex.Message + ")";
            }
        }

        public static unsafe void NonTemporalFill64(IntPtr ptr, ulong ulongCount, ulong value)
        {
            ulong bytes = ulongCount * 8UL;
            if (IsNativeAvailable && HasAvx2 && _avx2NtFill != null && ((ulong)ptr.ToInt64() & 31UL) == 0 && (bytes & 31UL) == 0)
            {
                _avx2NtFill(ptr, bytes, value);
            }
            else if (IsNativeAvailable && _ntFill64 != null)
            {
                _ntFill64(ptr, ulongCount, value);
            }
            else
            {
                ulong* p = (ulong*)ptr.ToPointer();
                for (ulong i = 0; i < ulongCount; i++) p[i] = value;
            }
        }

        public static void FlushCacheRange(IntPtr ptr, ulong byteLength)
        {
            if (IsNativeAvailable && _flushRange != null && byteLength >= 64)
                _flushRange(ptr, byteLength);
        }

        public static void HammerRowPair(IntPtr addrA, IntPtr addrB, ulong iterations)
        {
            if (IsNativeAvailable && _hammerPair != null)
                _hammerPair(addrA, addrB, iterations);
        }

        public static unsafe void HammerManyRows(IntPtr[] addresses, ulong iterations)
        {
            if (!IsNativeAvailable || _hammerArray == null || addresses == null || addresses.Length == 0) return;
            fixed (IntPtr* pArr = addresses)
            {
                _hammerArray((IntPtr)pArr, (ulong)addresses.Length, iterations);
            }
        }

        public static ulong MeasurePairConflictCycles(IntPtr addrA, IntPtr addrB, ulong iterations)
        {
            if (IsNativeAvailable && _measurePairCycles != null)
                return _measurePairCycles(addrA, addrB, iterations);
            return 0;
        }

        public static bool SelfTest()
        {
            if (!IsNativeAvailable) return false;
            IntPtr buf = VirtualAlloc(IntPtr.Zero, (UIntPtr)65536, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
            if (buf == IntPtr.Zero) return false;
            try
            {
                const ulong magic = 0xDEADBEEFCAFEBABEUL;
                NonTemporalFill64(buf, 8192, magic);
                FlushCacheRange(buf, 65536);
                HammerRowPair(buf, IntPtr.Add(buf, 8192), 100);
                IntPtr[] agg = new IntPtr[8];
                for (int i = 0; i < 8; i++) agg[i] = IntPtr.Add(buf, i * 4096);
                HammerManyRows(agg, 100);
                ulong cyc = MeasurePairConflictCycles(buf, IntPtr.Add(buf, 64), 32);
                ulong cycZero = MeasurePairConflictCycles(buf, buf, 0);
                if (cyc == 0 || cycZero != 0) return false;
                unsafe
                {
                    ulong* p = (ulong*)buf.ToPointer();
                    for (int i = 0; i < 8192; i++)
                        if (p[i] != magic) return false;
                }
                return true;
            }
            catch { return false; }
            finally { VirtualFree(buf, UIntPtr.Zero, MEM_RELEASE); }
        }
    }
}
