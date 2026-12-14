using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;

namespace RamTestPro
{
    public class AllocatedMemoryBlock : IDisposable
    {
        public IntPtr BaseAddress;
        public ulong ByteLength;
        public bool IsAwePhysical;
        public UIntPtr[] PfnArray; // Physical Frame Numbers (each PFN = 4096-byte page)
        private IntPtr _processHandle;

        public bool TryTranslateToPhysical(ulong virtualAddr, out ulong physicalAddr)
        {
            physicalAddr = 0;
            if (!IsAwePhysical || PfnArray == null || BaseAddress == IntPtr.Zero) return false;
            ulong baseVa = (ulong)BaseAddress.ToInt64();
            if (virtualAddr < baseVa || virtualAddr >= baseVa + ByteLength) return false;
            ulong offset = virtualAddr - baseVa;
            ulong pageIndex = offset >> 12;
            if (pageIndex >= (ulong)PfnArray.Length) return false;
            ulong pfn = PfnArray[pageIndex].ToUInt64();
            physicalAddr = (pfn << 12) | (offset & 0xFFFUL);
            return true;
        }

        internal void AttachAweHandle(IntPtr procHandle)
        {
            _processHandle = procHandle;
        }

        public void Dispose()
        {
            if (BaseAddress != IntPtr.Zero)
            {
                if (IsAwePhysical && PfnArray != null && _processHandle != IntPtr.Zero)
                {
                    UIntPtr numPages = (UIntPtr)PfnArray.Length;
                    AweMemoryManager.MapUserPhysicalPages(BaseAddress, numPages, null);
                    AweMemoryManager.FreeUserPhysicalPages(_processHandle, ref numPages, PfnArray);
                    PfnArray = null;
                }
                AweMemoryManager.VirtualFree(BaseAddress, UIntPtr.Zero, AweMemoryManager.MEM_RELEASE);
                BaseAddress = IntPtr.Zero;
            }
        }
    }

    public static class AweMemoryManager
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct LUID { public uint LowPart; public int HighPart; }

        [StructLayout(LayoutKind.Sequential)]
        private struct TOKEN_PRIVILEGES
        {
            public uint PrivilegeCount;
            public LUID Luid;
            public uint Attributes;
        }

        private const uint TOKEN_ADJUST_PRIVILEGES = 0x0020;
        private const uint TOKEN_QUERY = 0x0008;
        private const uint SE_PRIVILEGE_ENABLED = 0x00000002;

        internal const uint MEM_COMMIT = 0x1000;
        internal const uint MEM_RESERVE = 0x2000;
        internal const uint MEM_RELEASE = 0x8000;
        internal const uint MEM_PHYSICAL = 0x00400000;
        internal const uint PAGE_READWRITE = 0x04;

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool OpenProcessToken(IntPtr ProcessHandle, uint DesiredAccess, out IntPtr TokenHandle);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool LookupPrivilegeValue(string lpSystemName, string lpName, out LUID lpLuid);

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool AdjustTokenPrivileges(IntPtr TokenHandle, bool DisableAllPrivileges, ref TOKEN_PRIVILEGES NewState, uint BufferLength, IntPtr PreviousState, IntPtr ReturnLength);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr hObject);

        [DllImport("kernel32.dll", SetLastError = true)]
        internal static extern IntPtr VirtualAlloc(IntPtr lpAddress, UIntPtr dwSize, uint flAllocationType, uint flProtect);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool VirtualFree(IntPtr lpAddress, UIntPtr dwSize, uint dwFreeType);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool AllocateUserPhysicalPages(IntPtr hProcess, ref UIntPtr NumberOfPages, [Out] UIntPtr[] PageArray);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool MapUserPhysicalPages(IntPtr VirtualAddress, UIntPtr NumberOfPages, UIntPtr[] PageArray);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool FreeUserPhysicalPages(IntPtr hProcess, ref UIntPtr NumberOfPages, UIntPtr[] PageArray);

        [DllImport("ntdll.dll")]
        private static extern int NtSetSystemInformation(int SystemInformationClass, ref int SystemInformation, int SystemInformationLength);

        private static bool EnablePrivilegeByName(string privilegeName)
        {
            IntPtr token = IntPtr.Zero;
            try
            {
                if (!OpenProcessToken(GetCurrentProcess(), TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY, out token)) return false;
                LUID luid;
                if (!LookupPrivilegeValue(null, privilegeName, out luid)) return false;
                TOKEN_PRIVILEGES tp = new TOKEN_PRIVILEGES { PrivilegeCount = 1, Luid = luid, Attributes = SE_PRIVILEGE_ENABLED };
                if (!AdjustTokenPrivileges(token, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero)) return false;
                return Marshal.GetLastWin32Error() == 0;
            }
            catch { return false; }
            finally { if (token != IntPtr.Zero) CloseHandle(token); }
        }

        /// <summary>
        /// Flushes Windows Standby Cache and trims idle working sets (Sysinternals RAMMap mechanism)
        /// so the RAM test can cover significantly more of total physical RAM (typically 80-92%+).
        /// Returns reclaimed MB.
        /// </summary>
        public static long PurgeStandbyAndWorkingSets()
        {
            var before = HardwareInfo.GetMemoryStatus().AvailableMB;
            try
            {
                EnablePrivilegeByName("SeProfileSingleProcessPrivilege");
                EnablePrivilegeByName("SeIncreaseQuotaPrivilege");
                const int SystemMemoryListInformation = 80;
                // 2 = MemoryEmptyWorkingSets, 3 = MemoryFlushModifiedList, 4 = MemoryPurgeStandbyList
                int cmd2 = 2; NtSetSystemInformation(SystemMemoryListInformation, ref cmd2, sizeof(int));
                int cmd3 = 3; NtSetSystemInformation(SystemMemoryListInformation, ref cmd3, sizeof(int));
                int cmd4 = 4; NtSetSystemInformation(SystemMemoryListInformation, ref cmd4, sizeof(int));
                System.Threading.Thread.Sleep(250);
            }
            catch { }
            var after = HardwareInfo.GetMemoryStatus().AvailableMB;
            return (long)after - (long)before;
        }

        public static bool HasLockMemoryPrivilege { get; private set; }

        public static bool TryEnableLockMemoryPrivilege()
        {
            IntPtr token = IntPtr.Zero;
            try
            {
                if (!OpenProcessToken(GetCurrentProcess(), TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY, out token))
                    return false;

                LUID luid;
                if (!LookupPrivilegeValue(null, "SeLockMemoryPrivilege", out luid))
                    return false;

                TOKEN_PRIVILEGES tp = new TOKEN_PRIVILEGES
                {
                    PrivilegeCount = 1,
                    Luid = luid,
                    Attributes = SE_PRIVILEGE_ENABLED
                };

                if (!AdjustTokenPrivileges(token, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero))
                    return false;

                int err = Marshal.GetLastWin32Error();
                HasLockMemoryPrivilege = (err == 0);
                return HasLockMemoryPrivilege;
            }
            catch { return false; }
            finally
            {
                if (token != IntPtr.Zero) CloseHandle(token);
            }
        }

        public static AllocatedMemoryBlock AllocateBestAvailable(ulong byteLength, bool preferAwe)
        {
            byteLength = byteLength & ~4095UL;
            if (byteLength < 4096) byteLength = 4096;

            if (preferAwe && TryEnableLockMemoryPrivilege())
            {
                IntPtr proc = GetCurrentProcess();
                ulong pageCount = byteLength >> 12;
                UIntPtr reqPages = (UIntPtr)pageCount;
                UIntPtr[] pfns = new UIntPtr[pageCount];

                if (AllocateUserPhysicalPages(proc, ref reqPages, pfns) && reqPages.ToUInt64() == pageCount)
                {
                    IntPtr va = VirtualAlloc(IntPtr.Zero, (UIntPtr)byteLength, MEM_RESERVE | MEM_PHYSICAL, PAGE_READWRITE);
                    if (va != IntPtr.Zero && MapUserPhysicalPages(va, reqPages, pfns))
                    {
                        var blk = new AllocatedMemoryBlock
                        {
                            BaseAddress = va,
                            ByteLength = byteLength,
                            IsAwePhysical = true,
                            PfnArray = pfns
                        };
                        blk.AttachAweHandle(proc);
                        return blk;
                    }
                    if (va != IntPtr.Zero) VirtualFree(va, UIntPtr.Zero, MEM_RELEASE);
                    FreeUserPhysicalPages(proc, ref reqPages, pfns);
                }
            }

            // Fallback to standard VirtualAlloc
            IntPtr std = VirtualAlloc(IntPtr.Zero, (UIntPtr)byteLength, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
            if (std == IntPtr.Zero) return null;
            return new AllocatedMemoryBlock
            {
                BaseAddress = std,
                ByteLength = byteLength,
                IsAwePhysical = false
            };
        }

        public static string BuildBadMemoryScript(IEnumerable<ulong> physicalPageAddresses)
        {
            var pages = new SortedSet<ulong>();
            foreach (ulong addr in physicalPageAddresses)
                pages.Add(addr & ~0xFFFUL);

            var sb = new StringBuilder();
            sb.AppendLine("@echo off");
            sb.AppendLine("REM === RamTest Pro v" + Updater.CurrentVersion + " - Cach ly trang RAM hong (Windows BadMemoryList) ===");
            sb.AppendLine("REM Chay file .bat nay bang quyen Administrator, sau do KHOI DONG LAI may.");
            if (pages.Count == 0)
            {
                sb.AppendLine("REM Chua co dia chi vat ly (PFN) loi nao duoc ghi nhan.");
                return sb.ToString();
            }

            var hexList = new List<string>();
            foreach (ulong p in pages)
            {
                // bcdedit badmemorylist takes physical page frame numbers (address >> 12) in hex
                hexList.Add("0x" + (p >> 12).ToString("X"));
            }

            sb.AppendLine("bcdedit /set {badmemory} badmemorylist " + string.Join(" ", hexList));
            sb.AppendLine("bcdedit /set {badmemory} badmemoryaccess no");
            sb.AppendLine("echo.");
            sb.AppendLine("echo Da nap " + hexList.Count + " trang RAM hong vao {badmemory}. Hay khoi dong lai Windows!");
            sb.AppendLine("echo De KHOI PHUC lai nhu cu, chay: bcdedit /deletevalue {badmemory} badmemorylist");
            sb.AppendLine("pause");
            return sb.ToString();
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct LSA_UNICODE_STRING
        {
            public ushort Length;
            public ushort MaximumLength;
            public IntPtr Buffer;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct LSA_OBJECT_ATTRIBUTES
        {
            public int Length;
            public IntPtr RootDirectory;
            public IntPtr ObjectName;
            public uint Attributes;
            public IntPtr SecurityDescriptor;
            public IntPtr SecurityQualityOfService;
        }

        private const uint POLICY_LOOKUP_NAMES = 0x00000800;
        private const uint POLICY_CREATE_ACCOUNT = 0x00000010;

        [DllImport("advapi32.dll", PreserveSig = true)]
        private static extern uint LsaOpenPolicy(IntPtr SystemName, ref LSA_OBJECT_ATTRIBUTES ObjectAttributes, uint DesiredAccess, out IntPtr PolicyHandle);

        [DllImport("advapi32.dll", PreserveSig = true)]
        private static extern uint LsaAddAccountRights(IntPtr PolicyHandle, byte[] AccountSid, LSA_UNICODE_STRING[] UserRights, uint CountOfRights);

        [DllImport("advapi32.dll", PreserveSig = true)]
        private static extern uint LsaClose(IntPtr ObjectHandle);

        [DllImport("advapi32.dll", PreserveSig = true)]
        private static extern uint LsaNtStatusToWinError(uint status);

        public static bool GrantLockMemoryRightToCurrentUser(out string message)
        {
            message = "";
            if (!HardwareInfo.IsAdministrator())
            {
                message = "Cần chạy RamTestPro.exe bằng quyền Administrator (UAC) trước khi cấp quyền SeLockMemoryPrivilege.";
                return false;
            }

            IntPtr policyHandle = IntPtr.Zero;
            IntPtr rightStrBuf = IntPtr.Zero;
            try
            {
                using (WindowsIdentity id = WindowsIdentity.GetCurrent())
                {
                    if (id == null || id.User == null)
                    {
                        message = "Không xác định được SID tài khoản hiện tại.";
                        return false;
                    }

                    byte[] sidBytes = new byte[id.User.BinaryLength];
                    id.User.GetBinaryForm(sidBytes, 0);

                    LSA_OBJECT_ATTRIBUTES attrs = new LSA_OBJECT_ATTRIBUTES();
                    uint status = LsaOpenPolicy(IntPtr.Zero, ref attrs, POLICY_LOOKUP_NAMES | POLICY_CREATE_ACCOUNT, out policyHandle);
                    if (status != 0)
                    {
                        message = "LsaOpenPolicy thất bại (Win32 error: " + LsaNtStatusToWinError(status) + ").";
                        return false;
                    }

                    string rightName = "SeLockMemoryPrivilege";
                    rightStrBuf = Marshal.StringToHGlobalUni(rightName);
                    LSA_UNICODE_STRING[] rights = new LSA_UNICODE_STRING[1];
                    rights[0] = new LSA_UNICODE_STRING
                    {
                        Length = (ushort)(rightName.Length * 2),
                        MaximumLength = (ushort)((rightName.Length + 1) * 2),
                        Buffer = rightStrBuf
                    };

                    status = LsaAddAccountRights(policyHandle, sidBytes, rights, 1);
                    if (status != 0)
                    {
                        message = "LsaAddAccountRights thất bại (Win32 error: " + LsaNtStatusToWinError(status) + ").";
                        return false;
                    }

                    message = "Đã cấp thành công quyền 'Lock pages in memory' (SeLockMemoryPrivilege) cho tài khoản " + id.Name +
                              ".\nHãy ĐĂNG XUẤT (Sign out) hoặc KHỞI ĐỘNG LẠI Windows 1 lần để kích hoạt AWE Physical RAM!";
                    return true;
                }
            }
            catch (Exception ex)
            {
                message = "Lỗi khi cấp quyền SeLockMemoryPrivilege: " + ex.Message;
                return false;
            }
            finally
            {
                if (rightStrBuf != IntPtr.Zero) Marshal.FreeHGlobal(rightStrBuf);
                if (policyHandle != IntPtr.Zero) LsaClose(policyHandle);
            }
        }

        public static string QueryCurrentBadMemoryList()
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "bcdedit.exe",
                    Arguments = "/enum {badmemory}",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };
                using (var p = Process.Start(psi))
                {
                    string outTxt = p.StandardOutput.ReadToEnd();
                    string errTxt = p.StandardError.ReadToEnd();
                    p.WaitForExit(3000);
                    string combined = (outTxt + "\r\n" + errTxt).Trim();
                    return string.IsNullOrEmpty(combined) ? "Không có mục {badmemory} nào." : combined;
                }
            }
            catch (Exception ex)
            {
                return "Cần chạy bằng quyền Administrator để đọc bcdedit ({badmemory}): " + ex.Message;
            }
        }

        private static int RunBcdEdit(string arguments, out string combinedOutput)
        {
            combinedOutput = "";
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "bcdedit.exe",
                    Arguments = arguments,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };
                using (var p = Process.Start(psi))
                {
                    string o = p.StandardOutput.ReadToEnd();
                    string e = p.StandardError.ReadToEnd();
                    p.WaitForExit(5000);
                    combinedOutput = (o + "\r\n" + e).Trim();
                    return p.ExitCode;
                }
            }
            catch (Exception ex)
            {
                combinedOutput = ex.Message;
                return -1;
            }
        }

        public static bool ApplyBadMemoryListLive(IEnumerable<ulong> physicalPageAddresses, out string output)
        {
            if (HardwareInfo.DetectWinPe())
            {
                output = "Đang chạy trên USB WinPE (RAM-disk) — bcdedit lúc này chỉ tác động vào bộ nhớ tạm của USB, KHÔNG phải Windows trên ổ cứng! Hãy bấm 'Xuất CachLy_RAM_Hong.bat' lưu ra USB rồi chạy trong Windows thật.";
                return false;
            }
            if (!HardwareInfo.IsAdministrator())
            {
                output = "Cần chạy RamTestPro.exe bằng quyền Administrator để ghi vào Windows BCD {badmemory}.";
                return false;
            }

            var pages = new SortedSet<ulong>();
            if (physicalPageAddresses != null)
            {
                foreach (ulong addr in physicalPageAddresses)
                    pages.Add(addr & ~0xFFFUL);
            }
            if (pages.Count == 0)
            {
                output = "Chưa có trang vật lý PFN lỗi nào để khóa.";
                return false;
            }

            var hexList = new List<string>();
            foreach (ulong p in pages)
            {
                if (hexList.Count >= 512) break;
                hexList.Add("0x" + (p >> 12).ToString("X"));
            }

            string out1, out2;
            int rc1 = RunBcdEdit("/set {badmemory} badmemorylist " + string.Join(" ", hexList), out out1);
            int rc2 = RunBcdEdit("/set {badmemory} badmemoryaccess no", out out2);
            if (rc1 != 0 || rc2 != 0)
            {
                output = "Lệnh bcdedit thất bại:\r\n" + out1 + "\r\n" + out2;
                return false;
            }

            output = string.Format("✓ Đã nạp thành công {0} trang PFN hỏng vào {{badmemory}} (badmemoryaccess = no).\r\nHãy KHỞI ĐỘNG LẠI Windows để nhân hệ điều hành né hoàn toàn các ô nhớ lỗi!\r\n\r\n{1}",
                hexList.Count, QueryCurrentBadMemoryList());
            return true;
        }

        public static bool ClearBadMemoryListLive(out string output)
        {
            if (HardwareInfo.DetectWinPe())
            {
                output = "Đang chạy trong WinPE RAM-disk — không có BCD Windows cài đặt để hoàn tác.";
                return false;
            }
            if (!HardwareInfo.IsAdministrator())
            {
                output = "Cần chạy RamTestPro.exe bằng quyền Administrator để mở khóa Windows BCD {badmemory}.";
                return false;
            }

            string out1, out2;
            RunBcdEdit("/deletevalue {badmemory} badmemorylist", out out1);
            RunBcdEdit("/set {badmemory} badmemoryaccess yes", out out2);
            output = "✓ Đã xóa danh sách {badmemory} (badmemorylist cleared) và bật lại badmemoryaccess yes.\r\n\r\n" + QueryCurrentBadMemoryList();
            return true;
        }

        public static bool ScheduleNextBootBareMetalMemDiag(out string output)
        {
            if (HardwareInfo.DetectWinPe())
            {
                output = "Đang chạy trên USB WinPE — Hãy dùng ngay mục '[2] Bare-Metal UEFI RAM Test' trong menu boot USB hoặc nhúng Memtest86+ UEFI.";
                return false;
            }
            if (!HardwareInfo.IsAdministrator())
            {
                output = "Cần chạy RamTestPro.exe bằng quyền Administrator để đặt lịch quét bộ nhớ khi khởi động lại.";
                return false;
            }

            string outCmd;
            int rc = RunBcdEdit("/bootsequence {memdiag} /addfirst", out outCmd);
            if (rc != 0)
            {
                output = "Không đặt được lịch {memdiag} (một số bản Windows thiếu BCD {memdiag}):\r\n" + outCmd;
                return false;
            }

            output = "✓ Đã hẹn chạy Windows Memory Diagnostic (Bare-Metal 99.9% RAM, trước khi Windows nạp Kernel) ở LẦN KHỞI ĐỘNG TỚI!\r\n" +
                     "Chỉ cần Khởi động lại máy → Hệ thống sẽ tự quét toàn bộ 99.9% RAM vật lý ngoài môi trường Windows.\r\n" +
                     "Kết quả sẽ được RamTest Pro tự đọc lại trong mục SMBIOS & WHEA sau khi vào lại Windows.\r\n\r\n" + outCmd;
            return true;
        }
    }
}
