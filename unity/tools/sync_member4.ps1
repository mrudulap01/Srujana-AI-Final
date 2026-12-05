<#
.SYNOPSIS
    Sync Member 4's owned Unity folders from GitHub into unity\integrated.
.DESCRIPTION
    Clones/fetches https://github.com/Dhaval-code17/SurgiTwin.git into %TEMP%\m4_clone
    and mirrors ONLY Member 4's owned folders (Assets\Scripts\Simulation plus any new
    Assets\ or Assets\Scripts\ subfolder not in Member 3's folder list) with .meta files
    using robocopy. Never touches Member 3's folders. Defaults to -DryRun.
#>
param(
    [string]$Branch = "member-4-/simulation",
    [switch]$DryRun = $true
)

$ErrorActionPreference = "Stop"

$RepoUrl = "https://github.com/Dhaval-code17/SurgiTwin.git"
$CloneDir = Join-Path $env:TEMP "m4_clone"
$IntegratedRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\integrated")).Path
$SrcAssets = Join-Path $CloneDir "Assets"
$DstAssets = Join-Path $IntegratedRoot "Assets"

# Folders belonging to Member 3 or shared Unity template — NEVER touch
$Member3AssetsFolders = @(
    "Materials",
    "Models",
    "Prefabs",
    "Scenes",
    "Settings",
    "StreamingAssets",
    "Tests",
    "TextMesh Pro",
    "Textures",
    "TutorialInfo",
    "UI",
    "_Recovery",
    "Scripts"
)

$Member3ScriptsFolders = @(
    "Camera",
    "Core",
    "Integration",
    "Patient",
    "UI",
    "Utilities",
    "Visualization"
)

Write-Output "=== SurgiTwin Member 4 Sync ==="
Write-Output "Repo:       $RepoUrl"
Write-Output "Branch:     $Branch"
Write-Output "Clone dir:  $CloneDir"
Write-Output "Target:     $IntegratedRoot"
Write-Output "Mode:       $(if ($DryRun) { 'DRY-RUN (no files modified)' } else { 'LIVE SYNC' })"

if (Test-Path (Join-Path $CloneDir ".git")) {
    Write-Output "`nFetching latest commits in $CloneDir..."
    git -C $CloneDir fetch origin
    if ($LASTEXITCODE -ne 0) { throw "git fetch failed with exit code $LASTEXITCODE" }
    git -C $CloneDir checkout -B $Branch "origin/$Branch"
    if ($LASTEXITCODE -ne 0) { throw "git checkout origin/$Branch failed with exit code $LASTEXITCODE" }
    git -C $CloneDir reset --hard "origin/$Branch"
    if ($LASTEXITCODE -ne 0) { throw "git reset failed with exit code $LASTEXITCODE" }
} else {
    Write-Output "`nCloning $RepoUrl into $CloneDir..."
    git clone --branch $Branch $RepoUrl $CloneDir
    if ($LASTEXITCODE -ne 0) { throw "git clone failed with exit code $LASTEXITCODE" }
}

$LatestCommit = git -C $CloneDir log -n 1 --date=short --format="%h %ad %an %s"
Write-Output "Source HEAD: $LatestCommit"

if (-not (Test-Path $SrcAssets)) {
    throw "Source Assets folder not found at $SrcAssets"
}

function Invoke-MirrorFolder {
    param(
        [string]$RelFolder
    )
    $src = Join-Path $CloneDir $RelFolder
    $dst = Join-Path $IntegratedRoot $RelFolder
    if (-not (Test-Path $src)) {
        Write-Output "SKIP (absent in source): $RelFolder"
        return
    }

    Write-Output "`n--- Mirroring: $RelFolder ---"
    $roboArgs = @($src, $dst, "/MIR", "/FFT", "/NJH", "/NJS", "/NP")
    if ($DryRun) {
        $roboArgs += "/L"
    } else {
        New-Item -ItemType Directory -Force -Path $dst | Out-Null
    }

    & robocopy @roboArgs
    if ($LASTEXITCODE -ge 8) {
        throw "robocopy failed for $RelFolder with exit code $LASTEXITCODE"
    }

    $srcMeta = "$src.meta"
    $dstMeta = "$dst.meta"
    if (Test-Path $srcMeta) {
        if ($DryRun) {
            $same = (Test-Path $dstMeta) -and ((Get-FileHash $srcMeta -Algorithm SHA256).Hash -eq (Get-FileHash $dstMeta -Algorithm SHA256).Hash)
            if ($same) {
                Write-Output "  Meta unchanged: $RelFolder.meta"
            } else {
                Write-Output "  [DRY-RUN] Would copy meta: $RelFolder.meta"
            }
        } else {
            Copy-Item -Path $srcMeta -Destination $dstMeta -Force
            Write-Output "  Copied meta: $RelFolder.meta"
        }
    }
}

# 1. Always sync Assets\Scripts\Simulation
Invoke-MirrorFolder -RelFolder "Assets\Scripts\Simulation"

# 2. Any new Assets\Scripts\<Subfolder> owned by Member 4 (not in Member 3's list)
$srcScripts = Join-Path $SrcAssets "Scripts"
if (Test-Path $srcScripts) {
    Get-ChildItem -Path $srcScripts -Directory | ForEach-Object {
        if ($_.Name -ne "Simulation" -and ($Member3ScriptsFolders -notcontains $_.Name)) {
            Invoke-MirrorFolder -RelFolder ("Assets\Scripts\" + $_.Name)
        }
    }
}

# 3. Any new top-level Assets\<Subfolder> added by Member 4 (not in Member 3's Assets list)
Get-ChildItem -Path $SrcAssets -Directory | ForEach-Object {
    if ($Member3AssetsFolders -notcontains $_.Name) {
        Invoke-MirrorFolder -RelFolder ("Assets\" + $_.Name)
    }
}

Write-Output "`nSync complete ($(if ($DryRun) { 'DRY-RUN' } else { 'APPLIED' }))."
