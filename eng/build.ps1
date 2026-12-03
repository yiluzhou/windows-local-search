<#
  Full build + tests. Usage: powershell -File eng/build.ps1 [-Configuration Release] [-SkipTests]
#>
param(
    [string]$Configuration = 'Release',
    [switch]$SkipTests
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Push-Location $root
try {
    function Invoke-Step([string]$name, [scriptblock]$body) {
        Write-Host "==> $name" -ForegroundColor Cyan
        & $body
        if ($LASTEXITCODE -ne 0) { throw "$name failed (exit $LASTEXITCODE)" }
    }
    Invoke-Step 'pnpm install' { pnpm install --frozen-lockfile }
    Invoke-Step 'web build' { pnpm --filter '@local-search/web' build }
    Invoke-Step 'dotnet build' { dotnet build LocalSearch.slnx -c $Configuration -nologo }
    if (-not $SkipTests) {
        Invoke-Step 'web tests' { pnpm --filter '@local-search/web' test }
        Invoke-Step 'dotnet tests' { dotnet test --solution LocalSearch.slnx -c $Configuration --no-build }
    }
    Write-Host 'Build OK' -ForegroundColor Green
}
finally { Pop-Location }
