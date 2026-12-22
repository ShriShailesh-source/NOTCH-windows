param(
    [string]$InstallDir = "$env:LOCALAPPDATA\Programs\ISLAND",
    [switch]$RemoveUserData
)

$ErrorActionPreference = "SilentlyContinue"

Write-Host "Uninstalling ISLAND..." -ForegroundColor Cyan

# Stop running process
Get-Process -Name "ISLAND" | Stop-Process -Force
Start-Sleep -Milliseconds 400

# Remove startup registry entry if enabled
$runKey = "HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run"
if (Test-Path $runKey) {
    Remove-ItemProperty -Path $runKey -Name "ISLAND" -ErrorAction SilentlyContinue
}

# Remove Start Menu shortcut
$shortcutPath = Join-Path $env:APPDATA "Microsoft\Windows\Start Menu\Programs\ISLAND.lnk"
if (Test-Path $shortcutPath) {
    Remove-Item -Path $shortcutPath -Force
}

# Remove application files
if (Test-Path $InstallDir) {
    Remove-Item -Path $InstallDir -Recurse -Force
}

if ($RemoveUserData) {
    $dataDir = Join-Path $env:LOCALAPPDATA "ISLAND"
    if (Test-Path $dataDir) {
        Remove-Item -Path $dataDir -Recurse -Force
    }
}

Write-Host "ISLAND has been completely uninstalled." -ForegroundColor Green
