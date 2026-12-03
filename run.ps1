# StoreHelper'ı geliştirme modunda derleyip çalıştırır.
# Kullanım: .\run.ps1            (Debug)
#           .\run.ps1 -Release   (Release)
param(
    [switch]$Release
)
$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot 'src\StoreHelper.csproj'
$config  = if ($Release) { 'Release' } else { 'Debug' }

# Çalışan eski kopyayı kapat (aksi halde exe kilitli kalır)
Get-Process StoreHelper, MecoposStoreHelper -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 300

Write-Host "==> dotnet run ($config)" -ForegroundColor Cyan
dotnet run --project $project -c $config
exit $LASTEXITCODE
