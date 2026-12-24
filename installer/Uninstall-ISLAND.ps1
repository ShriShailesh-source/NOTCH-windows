param(
    [string]$InstallDir = "$env:LOCALAPPDATA\Programs\ISLAND",
    [switch]$RemoveUserData
)

$ErrorActionPreference = "SilentlyContinue"

Write-Host "Uninstalling ISLAND..." -ForegroundColor Cyan

# Refuse to touch a folder that isn't an ISLAND install
$InstallDir = [System.IO.Path]::GetFullPath($InstallDir).TrimEnd('\')
$exePath = Join-Path $InstallDir "ISLAND.exe"
if ((Test-Path -LiteralPath $InstallDir) -and -not (Test-Path -LiteralPath $exePath)) {
    Write-Host "Not uninstalling: $InstallDir has no ISLAND.exe." -ForegroundColor Red
    exit 1
}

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

# Remove the agent hooks while the program that knows how is still there
if (Test-Path -LiteralPath $exePath) {
    Start-Process -FilePath $exePath -ArgumentList "--remove-hooks" -Wait
}

# Remove application files
if (Test-Path -LiteralPath $InstallDir) {
    Remove-Item -LiteralPath $InstallDir -Recurse -Force
}

if ($RemoveUserData) {
    $dataDir = Join-Path $env:LOCALAPPDATA "ISLAND"
    if (Test-Path $dataDir) {
        Remove-Item -Path $dataDir -Recurse -Force
    }
}

Write-Host "ISLAND has been completely uninstalled." -ForegroundColor Green
