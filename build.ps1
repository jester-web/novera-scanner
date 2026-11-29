# Builds the NOX Scanner EXE and places it where the server serves downloads from.
#   .\build.ps1            -> Release EXE (asks for admin when the player runs it)  [use this for real players]
#   .\build.ps1 -DevExe    -> Debug EXE (runs without admin, for local testing only)
#   .\build.ps1 -Run       -> build, then start the server on http://localhost:5080
param([switch]$DevExe, [switch]$Run)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$config = if ($DevExe) { 'Debug' } else { 'Release' }

Write-Host "Scanner EXE derleniyor ($config)..." -ForegroundColor Cyan
dotnet build "$root\client\NoxScanner\NoxScanner.csproj" -c $config -nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'Scanner derlenemedi.' }

$exe = Join-Path $root "client\NoxScanner\bin\$config\net48\NoxScanner.exe"
$dest = Join-Path $root 'server\NoxServer\client-bin'
New-Item -ItemType Directory -Force $dest | Out-Null
Copy-Item $exe (Join-Path $dest 'NoxScanner.exe') -Force
Write-Host "EXE kopyalandı: $dest\NoxScanner.exe ($([math]::Round((Get-Item $exe).Length / 1KB)) KB)" -ForegroundColor Green

Write-Host 'Sunucu derleniyor...' -ForegroundColor Cyan
dotnet build "$root\server\NoxServer\NoxServer.csproj" -nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'Sunucu derlenemedi.' }

if ($Run) {
    Push-Location "$root\server\NoxServer"
    try { dotnet run --no-build } finally { Pop-Location }
}
