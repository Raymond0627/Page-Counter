<#
.SYNOPSIS
    Builds the PDF Page Counter setup.exe.

.DESCRIPTION
    Runs the full packaging pipeline:
      1. dotnet publish  - self-contained .NET 8 + Windows App SDK, win-x64
      2. stages the publish output into installer\staging
      3. compiles installer\setup.iss into installer\output\*Setup.exe

.PARAMETER Configuration
    Build configuration. Default: Release.

.PARAMETER Version
    Overrides AppVersion passed to the Inno Setup script.

.PARAMETER SkipPublish
    Reuses the existing installer\staging folder and only
    recompiles the installer. Useful when iterating on setup.iss.

.EXAMPLE
    .\build-installer.ps1
    .\build-installer.ps1 -Version 1.2.0
    .\build-installer.ps1 -SkipPublish
#>
[CmdletBinding()]
param(
    [string] $Configuration = 'Release',
    [string] $Version,
    [switch] $SkipPublish
)

$ErrorActionPreference = 'Stop'

$installerDir = $PSScriptRoot
$solutionDir  = Split-Path -Parent $installerDir
$appProj      = Join-Path $solutionDir 'PdfPageCounter.App\PdfPageCounter.App.csproj'
$stagingDir   = Join-Path $installerDir 'staging'
$outputDir    = Join-Path $installerDir 'output'

$rid            = 'win-x64'
$isccCandidates = @(
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
    "${env:ProgramFiles(x86)}\Inno Setup 5\ISCC.exe"
)

# Keep the installer filename/version in sync with the app project unless the
# caller explicitly overrides it.
if (-not $Version) {
    $versionMatch = Select-String -LiteralPath $appProj -Pattern '<Version>([^<]+)</Version>' |
        Select-Object -First 1
    if ($versionMatch) {
        $Version = $versionMatch.Matches[0].Groups[1].Value
    }
}

function Find-Dotnet {
    $cmd = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    foreach ($candidate in @('C:\dotnet\dotnet.exe', "$env:LOCALAPPDATA\Microsoft\dotnet\dotnet.exe")) {
        if (Test-Path -LiteralPath $candidate) { return $candidate }
    }
    throw 'The .NET SDK could not be found. Install .NET 8 SDK or pass a path via PATH.'
}

function Find-Iscc {
    foreach ($candidate in $isccCandidates) {
        if (Test-Path -LiteralPath $candidate) { return $candidate }
    }
    $cmd = Get-Command ISCC -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    throw 'Inno Setup (ISCC.exe) was not found. Install Inno Setup 6.'
}

if (-not $SkipPublish) {
    $dotnet = Find-Dotnet
    Write-Host "==> dotnet: $dotnet" -ForegroundColor Cyan

    # Always start from a clean staging folder so removed files cannot linger
    # in the installer from a previous run.
    Write-Host '==> Cleaning staging folders' -ForegroundColor Cyan
    Remove-Item -LiteralPath $stagingDir -Recurse -Force -ErrorAction SilentlyContinue
    New-Item -ItemType Directory -Path $stagingDir -Force | Out-Null

    Write-Host '==> Publishing self-contained ($rid, $Configuration)' -ForegroundColor Cyan
    & $dotnet publish $appProj `
        -c $Configuration `
        -p:Platform=x64 `
        -r $rid `
        --self-contained true `
        -o $stagingDir
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE." }

    # The SkiaSharp/PDFium NuGet packages ship a very large native PDB that is
    # not needed by the installed app. Keep the installer size reasonable.
    foreach ($pdbName in @('libSkiaSharp.pdb', 'pdfium.pdb', 'SkiaSharp.pdb')) {
        $pdb = Join-Path $stagingDir $pdbName
        if (Test-Path -LiteralPath $pdb) {
            Remove-Item -LiteralPath $pdb -Force
            Write-Host "==> Removed $pdbName from staging"
        }
    }
}

foreach ($required in @($stagingDir)) {
    if (-not (Test-Path -LiteralPath $required)) {
        throw "Missing '$required'. Run without -SkipPublish to build it."
    }
}

# setup.iss is the single source of truth for the executable name, so the two
# cannot drift apart when the app is renamed.
$issText = Get-Content -LiteralPath (Join-Path $installerDir 'setup.iss') -Raw
$appExeName = if ($issText -match '#define\s+MyAppExeName\s+"([^"]+)"') { $Matches[1] } else { $null }
if (-not $appExeName) {
    throw 'Could not read "#define MyAppExeName" from setup.iss.'
}

$stagedExe = Join-Path $stagingDir $appExeName
if (-not (Test-Path -LiteralPath $stagedExe)) {
    throw "Staged app executable not found: $stagedExe"
}

$iscc = Find-Iscc
Write-Host "==> Inno Setup: $iscc" -ForegroundColor Cyan

$issArgs = @((Join-Path $installerDir 'setup.iss'))
if ($Version) { $issArgs += "/DMyAppVersion=$Version" }

Write-Host '==> Compiling setup.iss' -ForegroundColor Cyan
& $iscc @issArgs
if ($LASTEXITCODE -ne 0) { throw "ISCC failed with exit code $LASTEXITCODE." }

$setup = Get-ChildItem -LiteralPath $outputDir -Filter '*.exe' -ErrorAction SilentlyContinue |
    Sort-Object LastWriteTime -Descending | Select-Object -First 1

if (-not $setup) { throw "No setup.exe was produced in $outputDir." }

Write-Host ''
Write-Host '==> Build complete' -ForegroundColor Green
Write-Host ("    " + $setup.FullName)
Write-Host ("    {0:N1} MB" -f ($setup.Length / 1MB))
