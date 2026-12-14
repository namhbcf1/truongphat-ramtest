using System;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace RamTestPro
{
    /// <summary>
    /// Generates a self-contained "WinPE boot kit": a script that uses the official Windows ADK + WinPE add-on
    /// (copype / DISM / MakeWinPEMedia) to build a bootable USB or ISO that auto-starts RamTestPro.exe at boot,
    /// testing ~97–99% of RAM because the full Windows kernel/drivers are not loaded.
    /// </summary>
    public static class WinPeBuilder
    {
        public const string AdkUrl = "https://learn.microsoft.com/windows-hardware/get-started/adk-install";
        public const string PcMemTestUrl = "https://github.com/martinwhitaker/pcmemtest";
        public const string MemTest86Url = "https://www.memtest86.com/download.htm";
        public const string VentoyUrl = "https://www.ventoy.net/en/download.html";

        public static string AdkRoot
        {
            get
            {
                string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
                if (string.IsNullOrEmpty(pf86)) pf86 = @"C:\Program Files (x86)";
                return Path.Combine(pf86, @"Windows Kits\10\Assessment and Deployment Kit");
            }
        }

        public static bool IsAdkInstalled
        {
            get
            {
                return File.Exists(Path.Combine(AdkRoot, @"Deployment Tools\DandISetEnv.bat"))
                    && Directory.Exists(Path.Combine(AdkRoot, @"Windows Preinstallation Environment\amd64"));
            }
        }

        public static string CreateKit(string targetDir)
        {
            Directory.CreateDirectory(targetDir);
            string exeSrc = Process.GetCurrentProcess().MainModule.FileName;
            string payload = Path.Combine(targetDir, "RamTestPro");
            Directory.CreateDirectory(payload);
            File.Copy(exeSrc, Path.Combine(payload, "RamTestPro.exe"), true);

            File.WriteAllText(Path.Combine(targetDir, "startnet.cmd"), BuildStartnet(), Encoding.ASCII);
            File.WriteAllText(Path.Combine(targetDir, "Tao_USB_WinPE_RamTestPro.cmd"), BuildMakeScript(), Encoding.ASCII);
            File.WriteAllText(Path.Combine(targetDir, "HUONG_DAN.txt"), BuildReadme(), new UTF8Encoding(true));
            return targetDir;
        }

        private static string BuildStartnet()
        {
            var sb = new StringBuilder();
            sb.AppendLine("@echo off");
            sb.AppendLine("wpeinit");
            sb.AppendLine("powercfg /s 8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c >nul 2>&1");
            sb.AppendLine("title RamTest Pro - WinPE Boot Test");
            sb.AppendLine("echo Dang tim RamTestPro tren USB...");
            sb.AppendLine("set RTP=");
            sb.AppendLine("for %%D in (C D E F G H I J K L M N O P Q R S T U V W Y Z) do (");
            sb.AppendLine("  if exist %%D:\\RamTestPro\\RamTestPro.exe if not defined RTP set RTP=%%D:\\RamTestPro");
            sb.AppendLine(")");
            sb.AppendLine("if not defined RTP set RTP=X:\\RamTestPro");
            sb.AppendLine("echo Chay tu %RTP% (bao cao HTML se luu ngay tren USB)");
            sb.AppendLine("cd /d %RTP%");
            sb.AppendLine("start \"\" \"%RTP%\\RamTestPro.exe\" --winpe-auto");
            sb.AppendLine("cmd /k");
            return sb.ToString();
        }

        private static string BuildMakeScript()
        {
            var sb = new StringBuilder();
            sb.AppendLine("@echo off");
            sb.AppendLine("setlocal EnableExtensions");
            sb.AppendLine("title Tao USB / ISO WinPE RamTest Pro");
            sb.AppendLine("net session >nul 2>&1 || (echo [LOI] Hay chuot phai - Run as administrator & pause & exit /b 1)");
            sb.AppendLine("set \"KIT=%~dp0\"");
            sb.AppendLine("set \"ADK=%ProgramFiles(x86)%\\Windows Kits\\10\\Assessment and Deployment Kit\"");
            sb.AppendLine("if not exist \"%ADK%\\Deployment Tools\\DandISetEnv.bat\" (");
            sb.AppendLine("  echo [LOI] Chua cai Windows ADK + WinPE add-on.");
            sb.AppendLine("  echo Tai tai: " + AdkUrl);
            sb.AppendLine("  echo Cai 2 goi: 'Windows ADK' (chon Deployment Tools) va 'Windows PE add-on'.");
            sb.AppendLine("  start \"\" \"" + AdkUrl + "\"");
            sb.AppendLine("  pause & exit /b 1");
            sb.AppendLine(")");
            sb.AppendLine("call \"%ADK%\\Deployment Tools\\DandISetEnv.bat\" >nul");
            sb.AppendLine("set \"WORK=%TEMP%\\RTP_WinPE\"");
            sb.AppendLine("set \"OC=%ADK%\\Windows Preinstallation Environment\\amd64\\WinPE_OCs\"");
            sb.AppendLine("if exist \"%WORK%\" (dism /Unmount-Image /MountDir:\"%WORK%\\mount\" /Discard >nul 2>&1 & rmdir /s /q \"%WORK%\")");
            sb.AppendLine("echo [1/5] Tao WinPE amd64...");
            sb.AppendLine("call copype amd64 \"%WORK%\" >nul || goto :fail");
            sb.AppendLine("echo [2/5] Mount boot.wim...");
            sb.AppendLine("dism /Mount-Image /ImageFile:\"%WORK%\\media\\sources\\boot.wim\" /Index:1 /MountDir:\"%WORK%\\mount\" || goto :fail");
            sb.AppendLine("echo [3/5] Them WMI + Scripting + .NET Framework (can cho RamTestPro WinForms)...");
            sb.AppendLine("for %%P in (WinPE-WMI WinPE-NetFx WinPE-Scripting WinPE-PowerShell) do (");
            sb.AppendLine("  dism /Add-Package /Image:\"%WORK%\\mount\" /PackagePath:\"%OC%\\%%P.cab\" >nul || goto :failmount");
            sb.AppendLine("  if exist \"%OC%\\en-us\\%%P_en-us.cab\" dism /Add-Package /Image:\"%WORK%\\mount\" /PackagePath:\"%OC%\\en-us\\%%P_en-us.cab\" >nul");
            sb.AppendLine(")");
            sb.AppendLine("echo [4/5] Cai RamTestPro + tu dong chay khi boot...");
            sb.AppendLine("xcopy /e /i /y \"%KIT%RamTestPro\" \"%WORK%\\mount\\RamTestPro\" >nul");
            sb.AppendLine("copy /y \"%KIT%startnet.cmd\" \"%WORK%\\mount\\Windows\\System32\\startnet.cmd\" >nul");
            sb.AppendLine("dism /Unmount-Image /MountDir:\"%WORK%\\mount\" /Commit || goto :fail");
            sb.AppendLine("xcopy /e /i /y \"%KIT%RamTestPro\" \"%WORK%\\media\\RamTestPro\" >nul");
            sb.AppendLine("echo.");
            sb.AppendLine("echo [5/5] Chon dau ra:");
            sb.AppendLine("echo   1 = Ghi thang ra USB (XOA SACH USB!)");
            sb.AppendLine("echo   2 = Tao file ISO (dung voi Ventoy / Rufus / may ao)");
            sb.AppendLine("set /p CH=Lua chon (1/2): ");
            sb.AppendLine("if \"%CH%\"==\"1\" goto :usb");
            sb.AppendLine("call MakeWinPEMedia /ISO \"%WORK%\" \"%KIT%RamTestPro_WinPE.iso\" || goto :fail");
            sb.AppendLine("echo [OK] Da tao: %KIT%RamTestPro_WinPE.iso");
            sb.AppendLine("goto :done");
            sb.AppendLine(":usb");
            sb.AppendLine("echo Danh sach o dia:");
            sb.AppendLine("wmic logicaldisk where drivetype=2 get deviceid,volumename,size");
            sb.AppendLine("set /p DRV=Nhap ky tu o USB (vi du F): ");
            sb.AppendLine("if \"%DRV%\"==\"\" goto :fail");
            sb.AppendLine("echo CANH BAO: USB %DRV%: se bi XOA SACH. Go YES de tiep tuc.");
            sb.AppendLine("set /p OK=Xac nhan: ");
            sb.AppendLine("if /i not \"%OK%\"==\"YES\" goto :done");
            sb.AppendLine("call MakeWinPEMedia /UFD \"%WORK%\" %DRV%: || goto :fail");
            sb.AppendLine("echo [OK] USB %DRV%: da san sang. Khoi dong may tu USB (tat Secure Boot neu can).");
            sb.AppendLine("goto :done");
            sb.AppendLine(":failmount");
            sb.AppendLine("dism /Unmount-Image /MountDir:\"%WORK%\\mount\" /Discard >nul 2>&1");
            sb.AppendLine(":fail");
            sb.AppendLine("echo [LOI] Tao WinPE that bai. Kiem tra ADK + WinPE add-on cung phien ban.");
            sb.AppendLine(":done");
            sb.AppendLine("pause");
            return sb.ToString();
        }

        private static string BuildReadme()
        {
            var sb = new StringBuilder();
            sb.AppendLine("RAMTEST PRO v" + Updater.CurrentVersion + " — BỘ TẠO USB BOOT WINPE");
            sb.AppendLine("==================================================");
            sb.AppendLine();
            sb.AppendLine("VÌ SAO CẦN TEST KHI BOOT?");
            sb.AppendLine("- Trong Windows, kernel + driver + dịch vụ giữ 1–2.5 GB RAM → chỉ test được ~85–90%.");
            sb.AppendLine("- WinPE chỉ chiếm ~300–500 MB → RamTestPro test được ~97–99% RAM.");
            sb.AppendLine("- Muốn phủ ~100% (cả vùng thấp < 1MB và vùng WinPE): chạy thêm PCMemTest / MemTest86 (UEFI, không cần Windows).");
            sb.AppendLine();
            sb.AppendLine("CÁCH TẠO (1 lần, ~10 phút):");
            sb.AppendLine("1. Cài Windows ADK (chọn 'Deployment Tools') + 'Windows PE add-on': " + AdkUrl);
            sb.AppendLine("2. Chuột phải 'Tao_USB_WinPE_RamTestPro.cmd' → Run as administrator.");
            sb.AppendLine("3. Chọn 1 = ghi thẳng USB (XÓA SẠCH USB) hoặc 2 = tạo file ISO.");
            sb.AppendLine("4. Cắm USB vào máy cần test → Boot Menu (F12/F11/F8/ESC) → chọn USB.");
            sb.AppendLine("   RamTestPro tự mở và tự chạy test MAX RAM. Báo cáo HTML lưu ngay trong USB\\RamTestPro\\.");
            sb.AppendLine();
            sb.AppendLine("PHỦ ~100% RAM (KHUYẾN NGHỊ CHO KTV) — DÙNG VENTOY ĐA BOOT:");
            sb.AppendLine("- Cài Ventoy lên USB: " + VentoyUrl);
            sb.AppendLine("- Chép vào USB: RamTestPro_WinPE.iso (tạo ở bước 3 chọn 2)");
            sb.AppendLine("  + PCMemTest (mã nguồn mở, UEFI): " + PcMemTestUrl);
            sb.AppendLine("  + hoặc MemTest86 Free (UEFI): " + MemTest86Url);
            sb.AppendLine("- Boot USB → chọn ISO cần chạy. 1 USB làm được cả 2 cách test.");
            sb.AppendLine();
            sb.AppendLine("LƯU Ý:");
            sb.AppendLine("- Nếu máy bật Secure Boot và không boot được ISO tự tạo: tạm tắt Secure Boot trong BIOS.");
            sb.AppendLine("- WinPE thường không có mạng → báo cáo được xếp hàng chờ, tự gửi lên Web Hub khi mở app lần sau trong Windows.");
            sb.AppendLine("- Cảm biến nhiệt trong WinPE hạn chế (chỉ ACPI Thermal Zone nếu BIOS hỗ trợ).");
            return sb.ToString();
        }
    }
}
