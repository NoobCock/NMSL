<#
.SYNOPSIS
    Builds Release and packages NMSL Battlefield distribution artifacts into dist\.

.DESCRIPTION
    Produces:
        dist\NMSLBattlefield-<version>\Server\   framework-dependent win-x64 publish
                                                 (+ Server\Mod + Server\Client for bootstrap)
        dist\NMSLBattlefield-<version>\Client\   framework-dependent win-x64 publish
                                                 (+ NMSL.Updater, no Mod folder)
        dist\NMSLBattlefield-<version>\Mod\      NMSL.Mod.dll + NMSL.Shared.Game.dll + INSTALL.txt (host ops)
        dist\NMSLBattlefield-<version>.zip       zip of the folder above

    Clients download the inject package AND self-update zip from the server on login;
    they do not ship Mod\. Client version mismatches launch NMSL.Updater.

    <version> is PluginVersion parsed from src\NMSL.Mod\NmslPlugin.cs
    (client package version also written from AppVersions.Client).

    The mod is built with -p:SkipDeploy=true so packaging never copies
    anything into the live game folder. Building the mod still READS
    BepInEx/Unity reference assemblies from the game install (see -GameDir).

    PowerShell 5.1 compatible. Run from anywhere:
        powershell -ExecutionPolicy Bypass -File scripts\package.ps1

.PARAMETER GameDir
    Optional override for the Getting Over It install folder used to resolve
    the mod's BepInEx/Unity reference assemblies (forwarded as -p:GameDir).
    Defaults to the path in Directory.Build.props.
#>
[CmdletBinding()]
param(
    [string]$GameDir = ''
)

$ErrorActionPreference = 'Stop'

# --- locations -------------------------------------------------------------

$repoRoot  = Split-Path -Parent $PSScriptRoot
$pluginCs  = Join-Path $repoRoot 'src\NMSL.Mod\NmslPlugin.cs'
$distRoot  = Join-Path $repoRoot 'dist'

# --- helpers ---------------------------------------------------------------

function Invoke-Dotnet {
    param(
        [Parameter(Mandatory = $true)][string]$Description,
        [Parameter(Mandatory = $true)][string[]]$Arguments
    )
    Write-Host ''
    Write-Host "==> $Description" -ForegroundColor Cyan
    Write-Host "    dotnet $($Arguments -join ' ')" -ForegroundColor DarkGray
    & dotnet @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet exited with code $LASTEXITCODE during: $Description"
    }
}

function Format-Size {
    param([long]$Bytes)
    if ($Bytes -ge 1GB) { return ('{0:N2} GB' -f ($Bytes / 1GB)) }
    if ($Bytes -ge 1MB) { return ('{0:N2} MB' -f ($Bytes / 1MB)) }
    if ($Bytes -ge 1KB) { return ('{0:N1} KB' -f ($Bytes / 1KB)) }
    return "$Bytes B"
}

function Get-FolderStats {
    param([string]$Path)
    $files = @(Get-ChildItem -Path $Path -Recurse -File)
    $bytes = ($files | Measure-Object -Property Length -Sum).Sum
    if ($null -eq $bytes) { $bytes = 0 }
    return New-Object PSObject -Property @{ Files = $files.Count; Bytes = [long]$bytes }
}

# --- version ---------------------------------------------------------------

if (-not (Test-Path $pluginCs)) { throw "Plugin source not found: $pluginCs" }
$pluginText = Get-Content -Raw -Path $pluginCs
if ($pluginText -notmatch 'PluginVersion\s*=\s*"([^"]+)"') {
    throw "Could not parse PluginVersion from $pluginCs"
}
$version   = $Matches[1]
$stageName = "NMSLBattlefield-$version"
$stageDir  = Join-Path $distRoot $stageName
$zipPath   = Join-Path $distRoot "$stageName.zip"

Write-Host "NMSL Battlefield packaging" -ForegroundColor Green
Write-Host "  version : $version (PluginVersion in NmslPlugin.cs)"
Write-Host "  repo    : $repoRoot"
Write-Host "  output  : $stageDir"

# --- clean previous output for this version (inside dist\ only) ------------

if (Test-Path $stageDir) { Remove-Item -Path $stageDir -Recurse -Force -Confirm:$false }
if (Test-Path $zipPath)  { Remove-Item -Path $zipPath  -Force -Confirm:$false }
New-Item -ItemType Directory -Force -Path $stageDir | Out-Null

$serverOut = Join-Path $stageDir 'Server'
$clientOut = Join-Path $stageDir 'Client'
$modOut    = Join-Path $stageDir 'Mod'

# --- Server + Client: framework-dependent win-x64 publish ------------------

Invoke-Dotnet -Description 'Publish NMSL.Server (Release, win-x64, framework-dependent)' -Arguments @(
    'publish', (Join-Path $repoRoot 'src\NMSL.Server'),
    '-c', 'Release', '-r', 'win-x64', '--self-contained', 'false',
    '-o', $serverOut
)

Invoke-Dotnet -Description 'Publish NMSL.Client (Release, win-x64, framework-dependent)' -Arguments @(
    'publish', (Join-Path $repoRoot 'src\NMSL.Client'),
    '-c', 'Release', '-r', 'win-x64', '--self-contained', 'false',
    '-o', $clientOut
)

# Updater must sit next to the client for self-update.
Invoke-Dotnet -Description 'Publish NMSL.Updater (Release, win-x64, framework-dependent)' -Arguments @(
    'publish', (Join-Path $repoRoot 'src\NMSL.Updater'),
    '-c', 'Release', '-r', 'win-x64', '--self-contained', 'false',
    '-o', $clientOut
)

# Stamp client version next to the published binaries.
Set-Content -Path (Join-Path $clientOut 'version.txt') -Value $version -Encoding ASCII

# --- Mod: Release build with deploy-to-game-folder disabled ----------------

$modArgs = @(
    'build', (Join-Path $repoRoot 'src\NMSL.Mod'),
    '-c', 'Release',
    '-p:SkipDeploy=true'
)
if ($GameDir -ne '') { $modArgs += "-p:GameDir=$GameDir" }
Invoke-Dotnet -Description 'Build NMSL.Mod (Release, SkipDeploy=true - live game folder untouched)' -Arguments $modArgs

New-Item -ItemType Directory -Force -Path $modOut | Out-Null
$modBin = Join-Path $repoRoot 'src\NMSL.Mod\bin\Release\net472'
foreach ($dll in @('NMSL.Mod.dll', 'NMSL.Shared.Game.dll')) {
    $src = Join-Path $modBin $dll
    if (-not (Test-Path $src)) { throw "Expected mod output missing: $src" }
    Copy-Item -Path $src -Destination $modOut -Force
}

# Ship the plugin next to the SERVER so it bootstraps a downloadable package at
# startup. Clients never receive Mod\ in their folder — they pull over TCP on login.
$serverMod = Join-Path $serverOut 'Mod'
New-Item -ItemType Directory -Force -Path $serverMod | Out-Null
foreach ($dll in @('NMSL.Mod.dll', 'NMSL.Shared.Game.dll')) {
    Copy-Item -Path (Join-Path $modOut $dll) -Destination $serverMod -Force
}
# Ship a full client publish next to the SERVER for self-update bootstrap.
$serverClient = Join-Path $serverOut 'Client'
if (Test-Path $serverClient) { Remove-Item -Path $serverClient -Recurse -Force -Confirm:$false }
New-Item -ItemType Directory -Force -Path $serverClient | Out-Null
Copy-Item -Path (Join-Path $clientOut '*') -Destination $serverClient -Recurse -Force

# Version stamp for server bootstrap / client update checks
Set-Content -Path (Join-Path $modOut 'version.txt') -Value $version -Encoding ASCII
Set-Content -Path (Join-Path $serverMod 'version.txt') -Value $version -Encoding ASCII
Set-Content -Path (Join-Path $clientOut 'version.txt') -Value $version -Encoding ASCII
Set-Content -Path (Join-Path $serverClient 'version.txt') -Value $version -Encoding ASCII
# Ensure no leftover Client\Mod from older packages
$legacyClientMod = Join-Path $clientOut 'Mod'
if (Test-Path $legacyClientMod) {
    Remove-Item -Path $legacyClientMod -Recurse -Force -Confirm:$false
    Write-Host "    Removed legacy Client\Mod (mod is server-hosted now)" -ForegroundColor DarkGray
}

# Optional offline BepInEx pack for auto-deploy without GitHub (best effort).
$bepVer = '5.4.23.2'
$bepZipName = "BepInEx_win_x64_$bepVer.zip"
$bepUrl = "https://github.com/BepInEx/BepInEx/releases/download/v$bepVer/$bepZipName"
$bepCache = Join-Path $distRoot "_cache"
$bepZip = Join-Path $bepCache $bepZipName
$clientBep = Join-Path $clientOut 'BepInExPack'
try {
    if (-not (Test-Path $bepZip)) {
        New-Item -ItemType Directory -Force -Path $bepCache | Out-Null
        Write-Host "==> Downloading BepInEx $bepVer for offline client auto-deploy" -ForegroundColor Cyan
        Invoke-WebRequest -Uri $bepUrl -OutFile $bepZip -UseBasicParsing
    }
    if (Test-Path $clientBep) { Remove-Item -Path $clientBep -Recurse -Force -Confirm:$false }
    New-Item -ItemType Directory -Force -Path $clientBep | Out-Null
    Expand-Archive -Path $bepZip -DestinationPath $clientBep -Force
    # Some zips nest one root folder — flatten if needed so Client\BepInExPack\BepInEx\ exists.
    if (-not (Test-Path (Join-Path $clientBep 'BepInEx\core\BepInEx.Preloader.dll'))) {
        $nested = Get-ChildItem -Path $clientBep -Directory | Select-Object -First 1
        if ($null -ne $nested -and (Test-Path (Join-Path $nested.FullName 'BepInEx\core\BepInEx.Preloader.dll'))) {
            Get-ChildItem -Path $nested.FullName | ForEach-Object {
                Move-Item -Path $_.FullName -Destination $clientBep -Force
            }
            Remove-Item -Path $nested.FullName -Recurse -Force -Confirm:$false
        }
    }
    if (-not (Test-Path (Join-Path $clientBep 'BepInEx\core\BepInEx.Preloader.dll'))) {
        throw "BepInEx pack extract missing Preloader under $clientBep"
    }
    Write-Host "    BepInExPack staged under Client\BepInExPack" -ForegroundColor DarkGray
}
catch {
    Write-Host "WARNING: could not stage BepInExPack for offline deploy: $_" -ForegroundColor Yellow
    Write-Host "         The client can still download BepInEx from GitHub at first install." -ForegroundColor Yellow
}

$installTxt = @'
NMSL Battlefield - mod delivery
===============================

The platform server hosts the inject package. Clients do NOT ship NMSL.Mod.dll.

Server:
  1. Keep NMSL.Mod.dll + NMSL.Shared.Game.dll under Server\Mod\
     (package.ps1 places them there). The server zips and serves them on start.
  2. Or publish a mod zip from the Server UI → Updates tab.

Client:
  1. Run NMSL.Client.exe and log in.
  2. On login the client downloads the mod into
     %APPDATA%\NMSLBattlefield\Inject
  3. Settings → set Game folder; platform launch mono-injects NMSL.
  4. Optional: Settings → FETCH MOD FROM SERVER / CHECK UPDATES

NMSL is never installed under BepInEx\plugins. Doorstop/BepInEx stay enabled
for other mods. This Mod\ folder in the package is for the server (and
manual host ops), not for copying into the client.

See docs\INSTALL.md for full platform setup.
'@
Set-Content -Path (Join-Path $modOut 'INSTALL.txt') -Value $installTxt -Encoding ASCII

# --- sanity checks before zipping ------------------------------------------

$requiredFiles = @(
    (Join-Path $serverOut 'NMSL.Server.exe'),
    (Join-Path $clientOut 'NMSL.Client.exe'),
    (Join-Path $modOut 'NMSL.Mod.dll'),
    (Join-Path $modOut 'NMSL.Shared.Game.dll'),
    (Join-Path $modOut 'INSTALL.txt')
)
foreach ($file in $requiredFiles) {
    if (-not (Test-Path $file)) { throw "Packaging incomplete - missing: $file" }
}

# --- zip -------------------------------------------------------------------

Write-Host ''
Write-Host "==> Zipping $stageName" -ForegroundColor Cyan
Compress-Archive -Path $stageDir -DestinationPath $zipPath -CompressionLevel Optimal -Force

# Verify the archive actually contains all three components.
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [System.IO.Compression.ZipFile]::OpenRead($zipPath)
try {
    $entryNames = @($zip.Entries | ForEach-Object { $_.FullName -replace '\\', '/' })
}
finally {
    $zip.Dispose()
}
foreach ($component in @('Server', 'Client', 'Mod')) {
    $prefix = "$stageName/$component/"
    $hit = @($entryNames | Where-Object { $_.StartsWith($prefix) })
    if ($hit.Count -eq 0) { throw "Zip verification failed - no entries under $prefix in $zipPath" }
}
Write-Host ("    {0} entries, all three components present." -f $entryNames.Count)

# --- summary ---------------------------------------------------------------

$rows = @()
foreach ($component in @('Server', 'Client', 'Mod')) {
    $stats = Get-FolderStats -Path (Join-Path $stageDir $component)
    $rows += New-Object PSObject -Property @{
        Artifact = "$stageName\$component"
        Files    = $stats.Files
        Size     = Format-Size $stats.Bytes
    }
}
$zipItem = Get-Item $zipPath
$rows += New-Object PSObject -Property @{
    Artifact = "$stageName.zip"
    Files    = $entryNames.Count
    Size     = Format-Size $zipItem.Length
}

Write-Host ''
Write-Host 'Produced artifacts:' -ForegroundColor Green
$rows | Select-Object Artifact, Files, Size | Format-Table -AutoSize | Out-String | Write-Host

Write-Host "Done. Distribution: $zipPath"
