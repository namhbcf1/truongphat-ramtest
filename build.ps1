param(
    [string]$Version = "",
    [switch]$WriteChecksums
)
$ErrorActionPreference = "Stop"
$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) {
    throw "Khong tim thay csc.exe tai $csc"
}

if ($Version) {
    $clean = $Version.TrimStart('v', 'V')
    Write-Host "Dong bo phien ban: $clean" -ForegroundColor Cyan
    (Get-Content "src\AssemblyInfo.cs" -Raw) `
        -replace 'AssemblyVersion\("[^"]+"\)', "AssemblyVersion(`"$clean.0`")" `
        -replace 'AssemblyFileVersion\("[^"]+"\)', "AssemblyFileVersion(`"$clean.0`")" `
        -replace 'AssemblyInformationalVersion\("[^"]+"\)', "AssemblyInformationalVersion(`"$clean`")" |
        Set-Content "src\AssemblyInfo.cs" -Encoding UTF8
    (Get-Content "src\DiagnosticsReporter.cs" -Raw) `
        -replace 'AppVersion = "[^"]+"', "AppVersion = `"$clean`"" |
        Set-Content "src\DiagnosticsReporter.cs" -Encoding UTF8
    (Get-Content "src\app.manifest" -Raw) `
        -replace 'assemblyIdentity version="[^"]+"', "assemblyIdentity version=`"$clean.0`"" |
        Set-Content "src\app.manifest" -Encoding UTF8
}

$iconArg = if (Test-Path "src\app.ico") { "/win32icon:src\app.ico" } else { "" }
$manifestArg = if (Test-Path "src\app.manifest") { "/win32manifest:src\app.manifest" } else { "" }
$resArgs = @()
if (Test-Path "src\embedded\ch341par.zip") { $resArgs += "/resource:src\embedded\ch341par.zip,RamTestPro.ch341par.zip" }
if (Test-Path "src\embedded\spdrw.zip") { $resArgs += "/resource:src\embedded\spdrw.zip,RamTestPro.spdrw.zip" }

& $csc /nologo /platform:x64 /unsafe /optimize+ /debug- /target:winexe $iconArg $manifestArg $resArgs `
    /out:"RamTestPro.exe" `
    /r:System.dll `
    /r:System.Core.dll `
    /r:System.Drawing.dll `
    /r:System.IO.Compression.dll `
    /r:System.IO.Compression.FileSystem.dll `
    /r:System.Management.dll `
    /r:System.Windows.Forms.dll `
    src\AssemblyInfo.cs src\Program.cs src\AutoProvisioner.cs src\HardwareInfo.cs src\SpdAnalyzer.cs src\DonorSpdGenerator.cs src\SpdHardwareBridge.cs src\AddressMapper.cs src\ThermalMonitor.cs src\WinPeBuilder.cs src\AdvancedDiagnostics.cs src\GpuSharedRamStressor.cs src\NativeMemoryOps.cs src\AweMemoryManager.cs src\FlightRecorder.cs src\DiagnosticsReporter.cs src\Updater.cs src\RamTestEngine.cs src\VisualControls.cs src\MainForm.cs

if ($LASTEXITCODE -ne 0) { throw "Build failed with exit code $LASTEXITCODE" }

$vi = (Get-Item "RamTestPro.exe").VersionInfo
Write-Host "Build thanh cong: RamTestPro.exe | Version=$($vi.FileVersion) | Company=$($vi.CompanyName) | Size=$([math]::Round((Get-Item 'RamTestPro.exe').Length/1KB,1)) KB" -ForegroundColor Green

if ($WriteChecksums -or $env:GITHUB_ACTIONS -eq "true") {
    $hash = (Get-FileHash "RamTestPro.exe" -Algorithm SHA256).Hash
    "$hash  RamTestPro.exe" | Set-Content "SHA256SUMS.txt" -Encoding ASCII
}
