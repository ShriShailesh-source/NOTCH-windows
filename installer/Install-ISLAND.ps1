param(
    [string]$InstallDir = "$env:LOCALAPPDATA\Programs\ISLAND",
    [switch]$LaunchAfterInstall
)

$ErrorActionPreference = "Stop"

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$payloadDir = Join-Path $scriptDir "app"
if (-not (Test-Path (Join-Path $payloadDir "ISLAND.exe"))) {
    $payloadDir = $scriptDir
}

if (-not (Test-Path (Join-Path $payloadDir "ISLAND.exe"))) {
    throw "Could not find ISLAND.exe in $payloadDir. Run from the packaged ISLAND distribution folder."
}

Write-Host "Installing ISLAND to $InstallDir ..." -ForegroundColor Cyan

# Never delete a folder that is not an ISLAND install
$InstallDir = [System.IO.Path]::GetFullPath($InstallDir).TrimEnd('\')
$sourceDir = [System.IO.Path]::GetFullPath($payloadDir).TrimEnd('\')
if ($InstallDir -eq $sourceDir) {
    throw "InstallDir is the folder being installed from: $InstallDir"
}
if ((Test-Path $InstallDir) -and
    (Get-ChildItem -LiteralPath $InstallDir -Force | Select-Object -First 1) -and
    -not (Test-Path (Join-Path $InstallDir "ISLAND.exe"))) {
    throw "Refusing to replace $InstallDir because it is not empty and has no ISLAND.exe."
}

# Copy to a staging folder first, so a failed copy leaves the current install untouched
$stagingDir = "$InstallDir.new"
$backupDir = "$InstallDir.old"
foreach ($dir in @($stagingDir, $backupDir)) {
    if (Test-Path $dir) { throw "Leftover folder found, check and remove it first: $dir" }
}
New-Item -ItemType Directory -Force -Path $stagingDir | Out-Null
Copy-Item -Path (Join-Path $payloadDir "*") -Destination $stagingDir -Recurse -Force

# Stop running instance if present
Get-Process -Name "ISLAND" -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 400

if (Test-Path $InstallDir) {
    Move-Item -LiteralPath $InstallDir -Destination $backupDir
}
try {
    Move-Item -LiteralPath $stagingDir -Destination $InstallDir
}
catch {
    if (Test-Path $backupDir) { Move-Item -LiteralPath $backupDir -Destination $InstallDir }
    throw
}
if (Test-Path $backupDir) {
    Remove-Item -LiteralPath $backupDir -Recurse -Force
}

# Create Start Menu shortcut
$startMenuDir = Join-Path $env:APPDATA "Microsoft\Windows\Start Menu\Programs"
$shortcutPath = Join-Path $startMenuDir "ISLAND.lnk"
$exePath = Join-Path $InstallDir "ISLAND.exe"

$wsh = New-Object -ComObject WScript.Shell
$shortcut = $wsh.CreateShortcut($shortcutPath)
$shortcut.TargetPath = $exePath
$shortcut.WorkingDirectory = $InstallDir
$shortcut.Description = "ISLAND — Dynamic Island for Windows 11"
$shortcut.IconLocation = "$exePath,0"
$shortcut.Save()

Write-Host "ISLAND installed successfully!" -ForegroundColor Green
Write-Host "Start Menu shortcut created: $shortcutPath"

if ($LaunchAfterInstall) {
    Start-Process -FilePath $exePath -WorkingDirectory $InstallDir
    Write-Host "ISLAND launched."
}
