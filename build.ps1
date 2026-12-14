param(
    [string]$Version = ""
)
$ErrorActionPreference = "Stop"
$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) {
    throw "Khong tim thay csc.exe tai $csc"
}

if ($Version) {
    $clean = $Version.TrimStart('v', 'V')
    Write-Host "Dong bo phien ban: $clean" -ForegroundColor Cyan
    (Get-Content "AssemblyInfo.cs" -Raw) `
        -replace 'AssemblyVersion\("[^"]+"\)', "AssemblyVersion(`"$clean.0`")" `
        -replace 'AssemblyFileVersion\("[^"]+"\)', "AssemblyFileVersion(`"$clean.0`")" `
        -replace 'AssemblyInformationalVersion\("[^"]+"\)', "AssemblyInformationalVersion(`"$clean`")" |
        Set-Content "AssemblyInfo.cs" -Encoding UTF8
    (Get-Content "DiagnosticsReporter.cs" -Raw) `
        -replace 'AppVersion = "[^"]+"', "AppVersion = `"$clean`"" |
        Set-Content "DiagnosticsReporter.cs" -Encoding UTF8
    (Get-Content "app.manifest" -Raw) `
        -replace 'assemblyIdentity version="[^"]+"', "assemblyIdentity version=`"$clean.0`"" |
        Set-Content "app.manifest" -Encoding UTF8
}

$iconArg = if (Test-Path "app.ico") { "/win32icon:app.ico" } else { "" }
$manifestArg = if (Test-Path "app.manifest") { "/win32manifest:app.manifest" } else { "" }

& $csc /nologo /platform:x64 /unsafe /optimize+ /debug- /target:winexe $iconArg $manifestArg `
    /out:"RamTestPro.exe" `
    /r:System.dll `
    /r:System.Core.dll `
    /r:System.Drawing.dll `
    /r:System.IO.Compression.dll `
    /r:System.IO.Compression.FileSystem.dll `
    /r:System.Management.dll `
    /r:System.Windows.Forms.dll `
    AssemblyInfo.cs Program.cs HardwareInfo.cs SpdAnalyzer.cs DonorSpdGenerator.cs SpdHardwareBridge.cs AddressMapper.cs ThermalMonitor.cs WinPeBuilder.cs AdvancedDiagnostics.cs GpuSharedRamStressor.cs NativeMemoryOps.cs AweMemoryManager.cs FlightRecorder.cs DiagnosticsReporter.cs Updater.cs RamTestEngine.cs VisualControls.cs MainForm.cs

if ($LASTEXITCODE -ne 0) { throw "Build failed with exit code $LASTEXITCODE" }

$vi = (Get-Item "RamTestPro.exe").VersionInfo
$hash = (Get-FileHash "RamTestPro.exe" -Algorithm SHA256).Hash
Write-Host "Build thanh cong: RamTestPro.exe | Version=$($vi.FileVersion) | Company=$($vi.CompanyName) | Size=$([math]::Round((Get-Item 'RamTestPro.exe').Length/1KB,1)) KB" -ForegroundColor Green
"$hash  RamTestPro.exe" | Set-Content "SHA256SUMS.txt" -Encoding ASCII
