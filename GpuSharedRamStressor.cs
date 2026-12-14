using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace RamTestPro
{
    public class GpuBackendProbe
    {
        public bool HasOpenClGpu;
        public string GpuName = "";
        public string BackendLabel = "PAT Write-Combine DMA (Fallback)";
    }

    public class GpuStressPassResult
    {
        public string BackendUsed;
        public string GpuName;
        public long BytesTransferred;
        public long ErrorsFound;
        public double DurationSeconds;
        public double ThroughputGBps
        {
            get
            {
                if (DurationSeconds <= 0.001) return 0;
                return (BytesTransferred / (1024.0 * 1024.0 * 1024.0)) / DurationSeconds;
            }
        }
    }

    /// <summary>
    /// Simultaneous iGPU Shared-VRAM &amp; Uncore DMA Memory Stressor.
    /// - Tier 1: Direct OpenCL 1.x C API (OpenCL.dll in System32): pins Shared System RAM (CL_MEM_ALLOC_HOST_PTR),
    ///   executes Host -> iGPU Write -> Hardware GPU Copy Engine -> Host Readback + 64-bit XOR check.
    ///   Catches laptop soldered LPDDR4x/LPDDR5 artifacts &amp; 0x116 / DMA bus instability missed by CPU-only tests.
    /// - Tier 2: WinPE / Basic-Display fallback via PAGE_READWRITE | PAGE_WRITECOMBINE (0x404) uncached WC bursts.
    /// </summary>
    public static class GpuSharedRamStressor
    {
        private const ulong CL_DEVICE_TYPE_GPU = 4UL;
        private const uint CL_DEVICE_NAME = 0x102BU;
        private const ulong CL_MEM_READ_WRITE = 1UL;
        private const ulong CL_MEM_ALLOC_HOST_PTR = 16UL;
        private const uint CL_TRUE = 1U;

        private const uint MEM_COMMIT = 0x1000;
        private const uint MEM_RESERVE = 0x2000;
        private const uint MEM_RELEASE = 0x8000;
        private const uint PAGE_READWRITE = 0x04;
        private const uint PAGE_WRITECOMBINE = 0x400;

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr VirtualAlloc(IntPtr lpAddress, UIntPtr dwSize, uint flAllocationType, uint flProtect);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool VirtualFree(IntPtr lpAddress, UIntPtr dwSize, uint dwFreeType);

        [DllImport("OpenCL.dll")]
        private static extern int clGetPlatformIDs(uint numEntries, IntPtr[] platforms, out uint numPlatforms);

        [DllImport("OpenCL.dll")]
        private static extern int clGetDeviceIDs(IntPtr platform, ulong deviceType, uint numEntries, IntPtr[] devices, out uint numDevices);

        [DllImport("OpenCL.dll")]
        private static extern int clGetDeviceInfo(IntPtr device, uint paramName, UIntPtr paramValueSize, byte[] paramValue, out UIntPtr paramValueSizeRet);

        [DllImport("OpenCL.dll")]
        private static extern IntPtr clCreateContext(IntPtr properties, uint numDevices, IntPtr[] devices, IntPtr pfnNotify, IntPtr userData, out int errcodeRet);

        [DllImport("OpenCL.dll")]
        private static extern IntPtr clCreateCommandQueue(IntPtr context, IntPtr device, ulong properties, out int errcodeRet);

        [DllImport("OpenCL.dll")]
        private static extern IntPtr clCreateBuffer(IntPtr context, ulong flags, UIntPtr size, IntPtr hostPtr, out int errcodeRet);

        [DllImport("OpenCL.dll")]
        private static extern int clEnqueueWriteBuffer(IntPtr queue, IntPtr buffer, uint blockingWrite, UIntPtr offset, UIntPtr size, IntPtr ptr, uint numEventsWait, IntPtr waitList, IntPtr ev);

        [DllImport("OpenCL.dll")]
        private static extern int clEnqueueCopyBuffer(IntPtr queue, IntPtr srcBuffer, IntPtr dstBuffer, UIntPtr srcOffset, UIntPtr dstOffset, UIntPtr size, uint numEventsWait, IntPtr waitList, IntPtr ev);

        [DllImport("OpenCL.dll")]
        private static extern int clEnqueueReadBuffer(IntPtr queue, IntPtr buffer, uint blockingRead, UIntPtr offset, UIntPtr size, IntPtr ptr, uint numEventsWait, IntPtr waitList, IntPtr ev);

        [DllImport("OpenCL.dll")]
        private static extern int clFinish(IntPtr queue);

        [DllImport("OpenCL.dll")]
        private static extern int clReleaseMemObject(IntPtr memobj);

        [DllImport("OpenCL.dll")]
        private static extern int clReleaseCommandQueue(IntPtr queue);

        [DllImport("OpenCL.dll")]
        private static extern int clReleaseContext(IntPtr context);

        private static GpuBackendProbe _cachedProbe;
        private static readonly object _probeLock = new object();

        public static GpuBackendProbe Probe()
        {
            lock (_probeLock)
            {
                if (_cachedProbe != null) return _cachedProbe;
                var res = new GpuBackendProbe();
                try
                {
                    IntPtr dev;
                    string name;
                    if (TryFindFirstGpuDevice(out dev, out name))
                    {
                        res.HasOpenClGpu = true;
                        res.GpuName = name;
                        res.BackendLabel = "OpenCL Shared-VRAM DMA (" + name + ")";
                    }
                }
                catch { }
                _cachedProbe = res;
                return res;
            }
        }

        private static bool TryFindFirstGpuDevice(out IntPtr device, out string deviceName)
        {
            device = IntPtr.Zero;
            deviceName = "";
            try
            {
                uint numPlat;
                int rc = clGetPlatformIDs(0, null, out numPlat);
                if (rc != 0 || numPlat == 0) return false;
                IntPtr[] plats = new IntPtr[Math.Min(16U, numPlat)];
                uint gotPlat;
                if (clGetPlatformIDs((uint)plats.Length, plats, out gotPlat) != 0 || gotPlat == 0) return false;

                for (uint p = 0; p < gotPlat; p++)
                {
                    uint numDev;
                    if (clGetDeviceIDs(plats[p], CL_DEVICE_TYPE_GPU, 0, null, out numDev) != 0 || numDev == 0) continue;
                    IntPtr[] devs = new IntPtr[Math.Min(8U, numDev)];
                    uint gotDev;
                    if (clGetDeviceIDs(plats[p], CL_DEVICE_TYPE_GPU, (uint)devs.Length, devs, out gotDev) != 0 || gotDev == 0) continue;

                    device = devs[0];
                    byte[] buf = new byte[256];
                    UIntPtr retSz;
                    if (clGetDeviceInfo(device, CL_DEVICE_NAME, (UIntPtr)buf.Length, buf, out retSz) == 0)
                    {
                        int len = (int)retSz.ToUInt64();
                        if (len > 0)
                            deviceName = Encoding.ASCII.GetString(buf, 0, Math.Min(buf.Length, len)).TrimEnd('\0', ' ');
                    }
                    if (string.IsNullOrEmpty(deviceName)) deviceName = "OpenCL GPU";
                    return true;
                }
            }
            catch { }
            return false;
        }

        public static unsafe GpuStressPassResult RunSharedRamDmaPass(
            int sizeMB,
            ulong seed,
            int bursts,
            Action<ulong, ulong, ulong> onBitError,
            CancellationToken ct)
        {
            var res = new GpuStressPassResult { BackendUsed = "PAT Write-Combine DMA", GpuName = "System WC Bus" };
            var sw = Stopwatch.StartNew();
            if (sizeMB < 4) sizeMB = 4;
            if (bursts < 1) bursts = 1;
            ulong byteLen = (ulong)sizeMB * 1024UL * 1024UL;
            ulong count = byteLen / 8UL;

            // Try Tier 1: OpenCL Hardware GPU DMA (Host <-> Shared VRAM Copy Engine)
            IntPtr gpuDev;
            string gpuName;
            if (TryFindFirstGpuDevice(out gpuDev, out gpuName))
            {
                IntPtr ctx = IntPtr.Zero;
                IntPtr q = IntPtr.Zero;
                IntPtr bufA = IntPtr.Zero;
                IntPtr bufB = IntPtr.Zero;
                IntPtr hostSrc = IntPtr.Zero;
                IntPtr hostDst = IntPtr.Zero;

                try
                {
                    int err;
                    ctx = clCreateContext(IntPtr.Zero, 1, new IntPtr[] { gpuDev }, IntPtr.Zero, IntPtr.Zero, out err);
                    if (ctx != IntPtr.Zero && err == 0)
                    {
                        q = clCreateCommandQueue(ctx, gpuDev, 0UL, out err);
                        if (q != IntPtr.Zero && err == 0)
                        {
                            ulong flags = CL_MEM_READ_WRITE | CL_MEM_ALLOC_HOST_PTR;
                            bufA = clCreateBuffer(ctx, flags, (UIntPtr)byteLen, IntPtr.Zero, out err);
                            if (bufA != IntPtr.Zero && err == 0)
                                bufB = clCreateBuffer(ctx, flags, (UIntPtr)byteLen, IntPtr.Zero, out err);

                            hostSrc = VirtualAlloc(IntPtr.Zero, (UIntPtr)byteLen, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
                            hostDst = VirtualAlloc(IntPtr.Zero, (UIntPtr)byteLen, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);

                            if (bufA != IntPtr.Zero && bufB != IntPtr.Zero && hostSrc != IntPtr.Zero && hostDst != IntPtr.Zero)
                            {
                                res.BackendUsed = "OpenCL Shared-VRAM DMA";
                                res.GpuName = gpuName;
                                ulong* ps = (ulong*)hostSrc.ToPointer();
                                ulong* pd = (ulong*)hostDst.ToPointer();

                                for (int b = 0; b < bursts && !ct.IsCancellationRequested; b++)
                                {
                                    ulong patSalt = (seed + (ulong)b) * 0x9E3779B97F4A7C15UL ^ 0xA5A55A5AF0F00F0FUL;
                                    for (ulong i = 0; i < count; i++)
                                        ps[i] = (i * 0x517CC1B727220A95UL) ^ patSalt;

                                    NativeMemoryOps.FlushCacheRange(hostSrc, byteLen);
                                    if (clEnqueueWriteBuffer(q, bufA, CL_TRUE, UIntPtr.Zero, (UIntPtr)byteLen, hostSrc, 0, IntPtr.Zero, IntPtr.Zero) != 0) break;
                                    if (clEnqueueCopyBuffer(q, bufA, bufB, UIntPtr.Zero, UIntPtr.Zero, (UIntPtr)byteLen, 0, IntPtr.Zero, IntPtr.Zero) != 0) break;
                                    if (clEnqueueReadBuffer(q, bufB, CL_TRUE, UIntPtr.Zero, (UIntPtr)byteLen, hostDst, 0, IntPtr.Zero, IntPtr.Zero) != 0) break;
                                    clFinish(q);
                                    res.BytesTransferred += (long)(byteLen * 3UL);

                                    for (ulong i = 0; i < count; i++)
                                    {
                                        ulong exp = ps[i];
                                        ulong act = pd[i];
                                        if (act != exp)
                                        {
                                            res.ErrorsFound++;
                                            if (onBitError != null) onBitError((ulong)(pd + i), exp, act);
                                        }
                                    }
                                }

                                sw.Stop();
                                res.DurationSeconds = sw.Elapsed.TotalSeconds;
                                if (res.BytesTransferred > 0) return res;
                            }
                        }
                    }
                }
                catch { }
                finally
                {
                    if (hostSrc != IntPtr.Zero) VirtualFree(hostSrc, UIntPtr.Zero, MEM_RELEASE);
                    if (hostDst != IntPtr.Zero) VirtualFree(hostDst, UIntPtr.Zero, MEM_RELEASE);
                    if (bufB != IntPtr.Zero) clReleaseMemObject(bufB);
                    if (bufA != IntPtr.Zero) clReleaseMemObject(bufA);
                    if (q != IntPtr.Zero) clReleaseCommandQueue(q);
                    if (ctx != IntPtr.Zero) clReleaseContext(ctx);
                }
            }

            // Tier 2: Universal Uncached PAT Write-Combining (PAGE_WRITECOMBINE) fallback (works inside minimal WinPE!)
            IntPtr wcBuf = VirtualAlloc(IntPtr.Zero, (UIntPtr)byteLen, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE | PAGE_WRITECOMBINE);
            if (wcBuf == IntPtr.Zero)
                wcBuf = VirtualAlloc(IntPtr.Zero, (UIntPtr)byteLen, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
            if (wcBuf != IntPtr.Zero)
            {
                try
                {
                    ulong* pw = (ulong*)wcBuf.ToPointer();
                    for (int b = 0; b < bursts && !ct.IsCancellationRequested; b++)
                    {
                        ulong patSalt = (seed + (ulong)b) * 0x9E3779B97F4A7C15UL ^ 0x55AA55AA00FF00FFUL;
                        for (ulong i = 0; i < count; i++)
                            pw[i] = (i * 0x2545F4914F6CDD1DUL) ^ patSalt;
                        NativeMemoryOps.FlushCacheRange(wcBuf, byteLen);
                        res.BytesTransferred += (long)(byteLen * 2UL);

                        for (ulong i = 0; i < count; i++)
                        {
                            ulong exp = (i * 0x2545F4914F6CDD1DUL) ^ patSalt;
                            ulong act = pw[i];
                            if (act != exp)
                            {
                                res.ErrorsFound++;
                                if (onBitError != null) onBitError((ulong)(pw + i), exp, act);
                            }
                        }
                    }
                }
                finally
                {
                    VirtualFree(wcBuf, UIntPtr.Zero, MEM_RELEASE);
                }
            }

            sw.Stop();
            res.DurationSeconds = sw.Elapsed.TotalSeconds;
            return res;
        }
    }
}
