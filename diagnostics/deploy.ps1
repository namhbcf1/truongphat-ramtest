$ErrorActionPreference = "Stop"
$env:Path = "C:\Program Files\nodejs;$env:APPDATA\npm;" + $env:Path

Write-Host "1. Kiem tra dang nhap Cloudflare Wrangler..." -ForegroundColor Cyan
npx.cmd -y wrangler whoami
if ($LASTEXITCODE -ne 0) {
    Write-Host "Chua dang nhap Cloudflare. Dang mo trinh duyet wrangler login..." -ForegroundColor Yellow
    npx.cmd -y wrangler login
    if ($LASTEXITCODE -ne 0) { throw "Dang nhap Cloudflare that bai." }
}

Write-Host "2. Tao D1 database 'ramtestpro-reports' (neu chua co)..." -ForegroundColor Cyan
$createOut = (npx.cmd -y wrangler d1 create ramtestpro-reports 2>&1) | Out-String
Write-Host $createOut
if ($createOut -match 'database_id\s*=\s*"([a-f0-9-]+)"') {
    $dbId = $Matches[1]
    Write-Host "Da lay database_id: $dbId" -ForegroundColor Green
    (Get-Content "wrangler.toml" -Raw) -replace 'REPLACE_WITH_D1_DATABASE_ID', $dbId | Set-Content "wrangler.toml" -Encoding UTF8
} else {
    $listOut = (npx.cmd -y wrangler d1 list --json 2>&1) | Out-String
    if ($listOut -match '"name"\s*:\s*"ramtestpro-reports"[\s\S]*?"uuid"\s*:\s*"([a-f0-9-]+)"') {
        $dbId = $Matches[1]
        Write-Host "Dung D1 co san database_id: $dbId" -ForegroundColor Green
        (Get-Content "wrangler.toml" -Raw) -replace 'REPLACE_WITH_D1_DATABASE_ID', $dbId | Set-Content "wrangler.toml" -Encoding UTF8
    }
}

Write-Host "3. Nap schema.sql len D1..." -ForegroundColor Cyan
npx.cmd -y wrangler d1 execute ramtestpro-reports --remote --file=schema.sql

Write-Host "4. Deploy Cloudflare Worker 'ramtestpro-reports'..." -ForegroundColor Cyan
npx.cmd -y wrangler deploy
Write-Host "HOAN TAT DEPLOY WORKER!" -ForegroundColor Green
