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

# Windows cannot delete the folder a window is sitting in
Set-Location $env:TEMP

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

Remove-Item -Path "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\ISLAND" -Recurse -Force
Remove-Item -LiteralPath (Join-Path $env:TEMP "ISLAND-screenshots") -Recurse -Force

if ($RemoveUserData) {
    $dataDir = Join-Path $env:LOCALAPPDATA "ISLAND"
    if (Test-Path $dataDir) {
        Remove-Item -Path $dataDir -Recurse -Force
    }
}

if (Test-Path -LiteralPath $InstallDir) {
    Write-Host "Some files could not be removed. Close ISLAND and delete this folder: $InstallDir" -ForegroundColor Yellow
    exit 1
}
Write-Host "ISLAND has been uninstalled." -ForegroundColor Green
if (-not $RemoveUserData) {
    Write-Host "Your settings and notes are still in $env:LOCALAPPDATA\ISLAND (delete it to remove them)."
}
