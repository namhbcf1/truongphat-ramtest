# RamTest Pro (TRUONGPHAT)

Công cụ kiểm tra, chẩn đoán & cứu hộ RAM chuyên sâu cho Windows 10/11 64-bit & WinPE — **1 file `.exe` độc lập (~493 KB), 100% Portable**.

## Tải về
- File thực thi & ISO Boot WinPE mới nhất: **[GitHub Releases](https://github.com/namhbcf1/truongphat-ramtest/releases/latest)** (`RamTestPro.exe`, `RamTestPro_WinPE.iso`).
- Web Hub xem báo cáo trực tuyến, tra cứu Serial bảo hành & giải mã chip No-POST: **[ramtestpro-reports.bangachieu2.workers.dev](https://ramtestpro-reports.bangachieu2.workers.dev/)**.

## Cấu trúc thư mục
- `RamTestPro.exe` — Ứng dụng chính (Portable 1 file).
- `RamTestPro_WinPE.iso` — File ISO Boot Dual-Boot (`WinPE 97–99% RAM` + `{memdiag}` UEFI/BIOS).
- `src/` — Toàn bộ mã nguồn C# (.NET Framework x64), biểu tượng (`app.ico`) & manifest (`app.manifest`).
- `diagnostics/` — Mã nguồn Cloudflare Worker, D1 schema & giao diện Web Hub.
- `build.ps1` — Script tự biên dịch `RamTestPro.exe` không cần Visual Studio.

## Tính năng chính (`v2.7.0`)
- **Lõi x64 Native Cache-Bypass (`AVX2 VMOVNTDQ` + `MOVNTI` + `CLFLUSH` + `MFENCE`) + 23 thuật toán bán dẫn & ép xung**: `Own Address`, `March C-/SS/LR/RAW`, `GALPAT`, `Solid/Checkerboard`, `Walking`, `Moving Inv`, `Random`, `Block Move`, `Modulo-20`, `Row-Miss / Bank Thrashing`, `Many-Sided Rowhammer`, `SSO/SSN`, `PRBS31`, `AVX2 Saturation`, `Atomic Contention`, `TM5 Mirror/Stride`, `FFT/VT3`, `iGPU Shared-VRAM & Write-Combine DMA`, `Thermal-Loaded Bit Fade`.
- **AWE Physical RAM (`AllocateUserPhysicalPages`) + Ánh xạ 7 dòng IMC CPU (`Intel Core 8–Ultra / AMD Zen 2–5`) + Đo Bank Conflict bằng `RDTSC`**: định vị đúng **Kênh / Rank / Chip C1–C8** & phát hiện lỗi đứt đường địa chỉ (`A0..A31`).
- **Hộp đen chống mất dấu khi BSOD / treo cứng (`FileOptions.WriteThrough`)**: tự động khôi phục địa chỉ lỗi sau khi sập nguồn giữa chừng.
- **Theo dõi Nhiệt độ & `VDIMM` trực tiếp**: đọc Shared Memory `HWiNFO64`, 1 chạm nạp `LibreHardwareMonitorLib.dll`, đọc SMBIOS Type 17 & phân loại lỗi do nóng vs chết chip.
- **Trạm Cứu Hộ RAM Không Lên Hình (No-POST) & SPD/FW Lab**: đọc/nạp trực tiếp qua `CH341A`, `SPD-Reader-Writer` (`Arduino COM` / `Mainboard SMBus`), giải mã chữ lưng chip IC (`Samsung / Hynix / Micron / Nanya / CXMT`), tổng hợp Donor Firmware chuẩn CRC-16 JEDEC (`DDR3/DDR4/DDR5`) và bảng đo VOM cứu nguồn.
- **Tạo USB / ISO Boot WinPE Dual-Boot (`{memdiag}` + `Memtest86+ UEFI`) & Khóa PFN Onboard 1 chạm**.
- **Báo cáo HTML / PDF đầy đủ + Cloudflare D1 Web Hub**: tự gửi báo cáo kèm QR code, tra cứu lịch sử Serial bảo hành và cập nhật trạng thái sửa inline.

## Tự biên dịch từ mã nguồn (Windows 10/11)
```powershell
.\build.ps1
```
Phát hành phiên bản mới (GitHub Actions tự build, kiểm thử 23 thuật toán, dựng `RamTestPro_WinPE.iso` và tạo GitHub Release):
```bash
git tag v2.7.0
git push origin main --tags
```
