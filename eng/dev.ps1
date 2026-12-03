<#
  Dev loop: runs the .NET host (no native window) on 127.0.0.1:47800 with a dev profile,
  plus the Vite dev server on 127.0.0.1:5173 (proxying /api to the host).
  Usage: powershell -File eng/dev.ps1 [-DataDir C:\path] [-NoVite] [-Port 47800]
#>
param(
    [string]$DataDir = (Join-Path $env:LOCALAPPDATA 'LocalSearch-dev'),
    [int]$Port = 47800,
    [switch]$NoVite
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

$env:LOCALSEARCH_HOME = $DataDir
$env:LOCALSEARCH_PORT = "$Port"
$env:LOCALSEARCH_DEV = '1'
$env:LOCALSEARCH_NO_WINDOW = '1'

dotnet build (Join-Path $root 'src\LocalSearch.App\LocalSearch.App.csproj') -nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'build failed' }
$exe = Join-Path $root 'src\LocalSearch.App\bin\Debug\net10.0-windows10.0.19041.0\LocalSearch.exe'
$host_ = Start-Process -FilePath $exe -PassThru -NoNewWindow
Write-Host "Host PID $($host_.Id) on http://127.0.0.1:$Port (data: $DataDir)"
try {
    if (-not $NoVite) {
        Push-Location (Join-Path $root 'src\web')
        try { pnpm dev } finally { Pop-Location }
    }
    else { Wait-Process -Id $host_.Id }
}
finally {
    if (-not $host_.HasExited) { Stop-Process -Id $host_.Id -Force }
}
