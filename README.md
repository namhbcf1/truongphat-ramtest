# RamTest Pro (TRUONGPHAT)

Công cụ kiểm tra & chẩn đoán RAM chuyên sâu cho Windows 10/11 64-bit — **1 file `.exe` độc lập (~120 KB), 100% Portable**.

## Tải về
Tải file `RamTestPro.exe` mới nhất tại mục **[Releases](https://github.com/namhbcf1/truongphat-ramtest/releases/latest)**.

## Tính năng chính
- **Lõi x64 Native Cache-Bypass (`AVX2 VMOVNTDQ` 256-bit + `MOVNTI` + `CLFLUSH` + `MFENCE`)**: ghi/đọc thẳng chip DRAM bỏ qua CPU Cache.
- **22 thuật toán chuẩn bán dẫn & ép xung**: `Own Address`, `March C- (10N)`, `March SS (22N • RDF/DRDF)`, `March LR (14N • Linked)`, `March RAW (26N)`, `GALPAT Window`, `Solid Bits`, `Checkerboard`, `Walking 1/0`, `Moving Inversions`, `Random 64-bit`, `Block Move`, `Modulo-20`, `Row-Miss / Bank Thrashing (8KB/16KB)`, `Many-Sided Rowhammer (8-Row TRR Bypass)`, `SSO / SSN (Vdroop)`, `PRBS31 Victim-Aggressor (Crosstalk/ISI)`, `AVX2 VMOVNTDQ Saturation`, `Atomic Contention & False Sharing`, `Mirror Move & Random Stride (TM5)`, `FFT / VT3 Butterfly (y-cruncher)`, `Thermal-Loaded Bit Fade`.
- **AWE Physical RAM (`AllocateUserPhysicalPages`)**: tự động yêu cầu quyền Administrator & cấp `SeLockMemoryPrivilege` để lấy địa chỉ vật lý (PFN thật).
- **Sơ đồ thanh RAM 2 mặt (`Rank 0 + Rank 1`) & Ma trận 64-bit LED**: hỗ trợ x8 1/2 mặt, x16/LPDDR và DDR5 Kênh con A/B.
- **Dò mặt lỗi (`CLFLUSH Thermal Probe` + Âm thanh Geiger)**: đo lỗi/giây theo thời gian thực để kết hợp khò/xịt lạnh tìm đúng chip hỏng.
- **Đo băng thông (`Write / Read / Copy GB/s`) & Độ trễ `Pointer Chasing` (`L1 → L2 → L3 → DRAM`)**.
- **Cứu RAM hàn Onboard**: xuất script `bcdedit {badmemory}` cách ly các trang PFN hỏng.
- **Báo cáo HTML / PDF đầy đủ** nhúng sẵn 3 biểu đồ SVG, bảng 12 bài test, SMBIOS Type 17 và WHEA/ECC.
- **Tự cập nhật qua GitHub Releases** và **tự động gửi báo cáo lỗi** về Cloudflare Worker riêng ([ramtestpro-reports.bangachieu2.workers.dev](https://ramtestpro-reports.bangachieu2.workers.dev/)).

## Tự biên dịch từ mã nguồn (Windows 10/11)
```powershell
.\build.ps1
```
Phát hành phiên bản mới (CI tự build, kiểm thử 12 thuật toán và tạo GitHub Release):
```bash
git tag v1.0.0
git push origin v1.0.0
```
