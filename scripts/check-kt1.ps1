$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
Push-Location $root
try {
    dotnet test ".\backend\SecurityLab.slnx" --configuration Release --logger "trx" --results-directory ".\TestResults"
    if ($LASTEXITCODE -ne 0) { [Console]::Error.WriteLine("Backend testovi nisu prosli."); exit 1 }
    Push-Location (Join-Path $root "frontend")
    try {
        npm.cmd ci --no-audit --no-fund
        if ($LASTEXITCODE -ne 0) { [Console]::Error.WriteLine("npm ci nije uspeo. Zaustavi Vite pre ponavljanja."); exit 1 }
        npm.cmd run build
        if ($LASTEXITCODE -ne 0) { [Console]::Error.WriteLine("Frontend build nije uspeo."); exit 1 }
    } finally { Pop-Location }
    Write-Host "Unit/HTTP tests and frontend build passed. Start AccessKt1, then run scripts/kt1-demo.ps1."
} finally { Pop-Location }
