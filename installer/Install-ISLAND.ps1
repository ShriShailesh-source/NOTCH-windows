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

# Stop running instance if present
Get-Process -Name "ISLAND" -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 400

if (Test-Path $InstallDir) {
    Remove-Item -Path $InstallDir -Recurse -Force
}
New-Item -ItemType Directory -Force -Path $InstallDir | Out-Null
Copy-Item -Path (Join-Path $payloadDir "*") -Destination $InstallDir -Recurse -Force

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
