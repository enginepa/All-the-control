param(
    [string]$Configuration = "Release",
    [switch]$NoRestore,
    [string]$DeployDir = "",
    [string]$PluginsDir = ""
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
$publishRoot = Join-Path $repoRoot "publish\ATC-Portable"

if (Test-Path $publishRoot) {
    Get-ChildItem -Force $publishRoot | Where-Object { $_.Name -ne 'data' } | Remove-Item -Recurse -Force
}
New-Item -ItemType Directory -Force -Path $publishRoot | Out-Null
New-Item -ItemType Directory -Force -Path (Join-Path $publishRoot "hosts\x64") | Out-Null
New-Item -ItemType Directory -Force -Path (Join-Path $publishRoot "hosts\x86") | Out-Null
New-Item -ItemType Directory -Force -Path (Join-Path $publishRoot "data") | Out-Null
New-Item -ItemType Directory -Force -Path (Join-Path $publishRoot "plugins") | Out-Null
New-Item -ItemType Directory -Force -Path (Join-Path $publishRoot "locales") | Out-Null

$extraArgs = @("-c", $Configuration, "--self-contained", "false", "-m:1", "--disable-build-servers")
if ($NoRestore) {
    $extraArgs += "--no-restore"
}

Write-Host "[1/5] Publishing ATC.App (Framework-Dependent x64, zero PublishTrimmed)..."
dotnet publish (Join-Path $repoRoot "src\ATC.App\ATC.App.csproj") @extraArgs -o $publishRoot
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Host "[2/5] Publishing ATC.Host.x64 (Framework-Dependent x64)..."
dotnet publish (Join-Path $repoRoot "src\ATC.Host.x64\ATC.Host.x64.csproj") @extraArgs -o (Join-Path $publishRoot "hosts\x64")
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Host "[3/5] Publishing ATC.Host.x86 (Framework-Dependent x86)..."
dotnet publish (Join-Path $repoRoot "src\ATC.Host.x86\ATC.Host.x86.csproj") @extraArgs -o (Join-Path $publishRoot "hosts\x86")
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Host "[4/5] Syncing declarative plugin metadata & native binaries..."
$repoPlugins = $null
$pluginCandidates = @()
if (-not [string]::IsNullOrWhiteSpace($PluginsDir)) {
    $pluginCandidates += [System.IO.Path]::GetFullPath($PluginsDir)
} else {
    $pluginCandidates += (Join-Path $repoRoot "plugins")
    $parentDir = Split-Path -Parent $repoRoot
    if (-not [string]::IsNullOrWhiteSpace($parentDir)) {
        $pluginCandidates += (Join-Path $parentDir "plugins")
    }
}
foreach ($cand in $pluginCandidates) {
    if ((Test-Path $cand) -and ((Get-ChildItem -Directory $cand | Where-Object { Test-Path (Join-Path $_.FullName "manifest.json") } | Measure-Object).Count -gt 0)) {
        $repoPlugins = $cand
        break
    }
}
if ([string]::IsNullOrWhiteSpace($repoPlugins)) {
    throw "Unable to locate plugins directory (checked: $($pluginCandidates -join ', ')). Pass -PluginsDir explicitly."
}
Write-Host "      Using plugins source: $repoPlugins"
$pluginsSln = Join-Path $repoPlugins "ATC.Plugins.sln"
if (Test-Path $pluginsSln) {
    Write-Host "      Building external plugin assemblies ($pluginsSln)..."
    $pluginBuildArgs = @("-c", $Configuration, "-m:1", "--disable-build-servers")
    if ($NoRestore) { $pluginBuildArgs += "--no-restore" }
    dotnet build $pluginsSln @pluginBuildArgs
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}
Get-ChildItem -Directory $repoPlugins | ForEach-Object {
    $srcPlugin = $_.FullName
    $manifestFile = Join-Path $srcPlugin "manifest.json"
    if (-not (Test-Path $manifestFile)) {
        return
    }
    $destPlugin = Join-Path (Join-Path $publishRoot "plugins") $_.Name
    New-Item -ItemType Directory -Force -Path $destPlugin | Out-Null
    Copy-Item -Force $manifestFile (Join-Path $destPlugin "manifest.json")

    foreach ($subDir in @("bin", "ui", "devices", "locales", "native")) {
        $srcSub = Join-Path $srcPlugin $subDir
        if (Test-Path $srcSub) {
            Copy-Item -Recurse -Force $srcSub (Join-Path $destPlugin $subDir)
        }
    }
}

Write-Host "[5/5] Syncing root i18n locales/*.json..."
$repoLocales = Join-Path $repoRoot "locales"
if (Test-Path $repoLocales) {
    Copy-Item -Force (Join-Path $repoLocales "*.json") (Join-Path $publishRoot "locales")
}

Write-Host "[DONE] Pure .NET portable green distribution ready at: $publishRoot"

if (-not [string]::IsNullOrWhiteSpace($DeployDir)) {
    $targetDir = [System.IO.Path]::GetFullPath($DeployDir)
    $parentDir = Split-Path -Parent $targetDir
    $leafName = Split-Path -Leaf $targetDir
    $stageDir = Join-Path $parentDir ($leafName + "-Stage-" + [Guid]::NewGuid().ToString("N").Substring(0, 6))
    Write-Host "[DEPLOY] Syncing clean copy (stripping workspace NTFS labels, preserving data/) to: $targetDir"
    New-Item -ItemType Directory -Force -Path $stageDir | Out-Null
    robocopy $publishRoot $stageDir /E /XD data /COPY:DAT /R:1 /W:1 /NFL /NDL /NJH /NJS | Out-Null
    if ($LASTEXITCODE -ge 8) { throw "Robocopy binaries failed with exit code $LASTEXITCODE" }
    $existingData = Join-Path $targetDir "data"
    if (Test-Path $existingData) {
        robocopy $existingData (Join-Path $stageDir "data") /E /COPY:DAT /R:1 /W:1 /NFL /NDL /NJH /NJS | Out-Null
        if ($LASTEXITCODE -ge 8) { throw "Robocopy data failed with exit code $LASTEXITCODE" }
    }
    if (Test-Path $targetDir) {
        Remove-Item -Recurse -Force $targetDir
    }
    Rename-Item -Path $stageDir -NewName $leafName
    Write-Host "[DEPLOY DONE] Clean portable runtime deployed at: $targetDir"
}
