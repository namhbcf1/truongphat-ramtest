using System;
using System.Runtime.InteropServices;

namespace RamTestPro
{
    /// <summary>
    /// Native x64 cache-bypass memory kernels (MOVNTI + SFENCE, CLFLUSH + MFENCE, Double-Sided Rowhammer).
    /// Falls back safely to managed code if executable allocation is restricted by OS policy.
    /// </summary>
    public static class NativeMemoryOps
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr VirtualAlloc(IntPtr lpAddress, UIntPtr dwSize, uint flAllocationType, uint flProtect);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool VirtualProtect(IntPtr lpAddress, UIntPtr dwSize, uint flNewProtect, out uint lpflOldProtect);

        private const uint MEM_COMMIT = 0x1000;
        private const uint MEM_RESERVE = 0x2000;
        private const uint PAGE_READWRITE = 0x04;
        private const uint PAGE_EXECUTE_READ = 0x20;

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void NtFill64Delegate(IntPtr ptr, ulong count, ulong value);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void FlushRangeDelegate(IntPtr ptr, ulong byteLength);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void HammerPairDelegate(IntPtr addrA, IntPtr addrB, ulong iterations);

        private static NtFill64Delegate _ntFill64;
        private static FlushRangeDelegate _flushRange;
        private static HammerPairDelegate _hammerPair;
        private static bool _initialized;

        public static bool IsNativeAvailable { get; private set; }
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
                // 1) NtFill64(rcx=ptr, rdx=count, r8=value):
                //    test rdx, rdx; jz +13; loop: movnti [rcx], r8; add rcx, 8; dec rdx; jnz -13; sfence; ret
                byte[] codeFill = new byte[] {
                    0x48, 0x85, 0xD2,             // test rdx, rdx
                    0x74, 0x0D,                   // jz done (+13)
                    0x4C, 0x0F, 0xC3, 0x01,       // movnti qword ptr [rcx], r8
                    0x48, 0x83, 0xC1, 0x08,       // add rcx, 8
                    0x48, 0xFF, 0xCA,             // dec rdx
                    0x75, 0xF3,                   // jnz loop (-13)
                    0x0F, 0xAE, 0xF8,             // sfence
                    0xC3                          // ret
                };

                // 2) FlushRange(rcx=ptr, rdx=byteLength):
                //    shr rdx, 6; test rdx, rdx; jz +12; loop: clflush [rcx]; add rcx, 64; dec rdx; jnz -12; mfence; ret
                byte[] codeFlush = new byte[] {
                    0x48, 0xC1, 0xEA, 0x06,       // shr rdx, 6
                    0x48, 0x85, 0xD2,             // test rdx, rdx
                    0x74, 0x0C,                   // jz done (+12)
                    0x0F, 0xAE, 0x39,             // clflush [rcx]
                    0x48, 0x83, 0xC1, 0x40,       // add rcx, 64
                    0x48, 0xFF, 0xCA,             // dec rdx
                    0x75, 0xF4,                   // jnz loop (-12)
                    0x0F, 0xAE, 0xF0,             // mfence
                    0xC3                          // ret
                };

                // 3) HammerPair(rcx=addrA, rdx=addrB, r8=iterations):
                //    test r8, r8; jz +18; loop: mov eax,[rcx]; mov eax,[rdx]; clflush [rcx]; clflush [rdx]; mfence; dec r8; jnz -18; ret
                byte[] codeHammer = new byte[] {
                    0x4D, 0x85, 0xC0,             // test r8, r8
                    0x74, 0x12,                   // jz done (+18)
                    0x8B, 0x01,                   // mov eax, [rcx]
                    0x8B, 0x02,                   // mov eax, [rdx]
                    0x0F, 0xAE, 0x39,             // clflush [rcx]
                    0x0F, 0xAE, 0x3A,             // clflush [rdx]
                    0x0F, 0xAE, 0xF0,             // mfence
                    0x49, 0xFF, 0xC8,             // dec r8
                    0x75, 0xEE,                   // jnz loop (-18)
                    0xC3                          // ret
                };

                IntPtr page = VirtualAlloc(IntPtr.Zero, (UIntPtr)4096, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
                if (page == IntPtr.Zero)
                {
                    IsNativeAvailable = false;
                    StatusText = "Fallback (VirtualAlloc failed)";
                    return;
                }

                IntPtr pFill = page;
                IntPtr pFlush = IntPtr.Add(page, 64);
                IntPtr pHammer = IntPtr.Add(page, 128);

                Marshal.Copy(codeFill, 0, pFill, codeFill.Length);
                Marshal.Copy(codeFlush, 0, pFlush, codeFlush.Length);
                Marshal.Copy(codeHammer, 0, pHammer, codeHammer.Length);

                uint oldProt;
                if (!VirtualProtect(page, (UIntPtr)4096, PAGE_EXECUTE_READ, out oldProt))
                {
                    IsNativeAvailable = false;
                    StatusText = "Fallback (W^X policy)";
                    return;
                }

                _ntFill64 = (NtFill64Delegate)Marshal.GetDelegateForFunctionPointer(pFill, typeof(NtFill64Delegate));
                _flushRange = (FlushRangeDelegate)Marshal.GetDelegateForFunctionPointer(pFlush, typeof(FlushRangeDelegate));
                _hammerPair = (HammerPairDelegate)Marshal.GetDelegateForFunctionPointer(pHammer, typeof(HammerPairDelegate));

                IsNativeAvailable = true;
                StatusText = "x64 Native (MOVNTI + CLFLUSH + MFENCE)";
            }
            catch (Exception ex)
            {
                IsNativeAvailable = false;
                StatusText = "Fallback (" + ex.Message + ")";
            }
        }

        public static unsafe void NonTemporalFill64(IntPtr ptr, ulong ulongCount, ulong value)
        {
            if (IsNativeAvailable && _ntFill64 != null)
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
            {
                _flushRange(ptr, byteLength);
            }
        }

        public static void HammerRowPair(IntPtr addrA, IntPtr addrB, ulong iterations)
        {
            if (IsNativeAvailable && _hammerPair != null)
            {
                _hammerPair(addrA, addrB, iterations);
            }
        }

        public static bool SelfTest()
        {
            if (!IsNativeAvailable) return false;
            IntPtr buf = VirtualAlloc(IntPtr.Zero, (UIntPtr)8192, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
            if (buf == IntPtr.Zero) return false;
            try
            {
                const ulong magic = 0xDEADBEEFCAFEBABEUL;
                NonTemporalFill64(buf, 1024, magic);
                FlushCacheRange(buf, 8192);
                HammerRowPair(buf, IntPtr.Add(buf, 4096), 200);
                unsafe
                {
                    ulong* p = (ulong*)buf.ToPointer();
                    for (int i = 0; i < 1024; i++)
                        if (p[i] != magic) return false;
                }
                return true;
            }
            catch { return false; }
        }
    }
}
