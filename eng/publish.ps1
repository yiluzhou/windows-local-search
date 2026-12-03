<#
  Builds the installer and portable package with Velopack.
  Usage: powershell -File eng/publish.ps1 -Version 0.1.0 [-SkipWeb] [-Channel win]
  Output (artifacts/release): WindowsLocalSearch-win-Setup.exe, -Portable.zip, RELEASES/feed files.
#>
param(
    [Parameter(Mandatory = $true)][string]$Version,
    [string]$Channel = 'win',
    [switch]$SkipWeb
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$publishDir = Join-Path $root 'artifacts\publish\app'
$releaseDir = Join-Path $root 'artifacts\release'
Push-Location $root
try {
    if (-not $SkipWeb) {
        pnpm install --frozen-lockfile
        if ($LASTEXITCODE -ne 0) { throw 'pnpm install failed' }
        pnpm --filter '@local-search/web' build
        if ($LASTEXITCODE -ne 0) { throw 'web build failed' }
    }

    if (Test-Path $publishDir) { Remove-Item -Recurse -Force $publishDir }
    dotnet publish src/LocalSearch.App/LocalSearch.App.csproj -c Release -r win-x64 --self-contained true `
        -p:Version=$Version -p:PublishReadyToRun=true -p:DebugType=none -o $publishDir -nologo
    if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed' }

    # Drop native assets for other platforms that some packages carry.
    Get-ChildItem $publishDir -Directory -Filter runtimes -ErrorAction SilentlyContinue | ForEach-Object {
        Get-ChildItem $_.FullName -Directory | Where-Object { $_.Name -notlike 'win*' } | Remove-Item -Recurse -Force
    }

    dotnet tool restore | Out-Null
    New-Item -ItemType Directory -Force $releaseDir | Out-Null
    dotnet vpk pack --packId WindowsLocalSearch --packVersion $Version --packDir $publishDir --mainExe LocalSearch.exe `
        --packTitle 'Local Search' --packAuthors 'Windows Local Search' --icon src/LocalSearch.App/Assets/app.ico `
        --channel $Channel --runtime win-x64 --outputDir $releaseDir
    if ($LASTEXITCODE -ne 0) { throw 'vpk pack failed' }

    Get-ChildItem $releaseDir | ForEach-Object {
        $hash = (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
        "{0}  {1}" -f $hash, $_.Name
    } | Set-Content -Encoding ascii (Join-Path $releaseDir 'SHA256SUMS.txt')
    Write-Host "Release files in $releaseDir" -ForegroundColor Green
    Get-ChildItem $releaseDir | Format-Table Name, @{ n = 'MB'; e = { [math]::Round($_.Length / 1MB, 1) } } -AutoSize
}
finally { Pop-Location }
