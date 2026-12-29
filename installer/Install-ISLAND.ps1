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
    if (-not (Test-Path $dir)) { continue }
    # An interrupted install leaves these behind; only clear one that is clearly ours
    $safe = (Test-Path (Join-Path $dir "ISLAND.exe")) -and
            (($dir -eq $stagingDir) -or (Test-Path (Join-Path $InstallDir "ISLAND.exe")))
    if (-not $safe) { throw "Leftover folder found, check and remove it first: $dir" }
    Remove-Item -LiteralPath $dir -Recurse -Force
}
New-Item -ItemType Directory -Force -Path $stagingDir | Out-Null
Copy-Item -Path (Join-Path $payloadDir "*") -Destination $stagingDir -Recurse -Force

# Stop running instance if present
Get-Process -Name "ISLAND" -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 400

if (Test-Path $InstallDir) {
    # An agent may be using ISLAND-Bridge.exe for a moment, which keeps the folder in place
    for ($try = 1; ; $try++) {
        try { Move-Item -LiteralPath $InstallDir -Destination $backupDir; break }
        catch { if ($try -ge 10) { throw }; Start-Sleep -Milliseconds 300 }
    }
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

# Keep the uninstaller with the app and list ISLAND in Windows Settings > Apps
$uninstaller = Join-Path $scriptDir "Uninstall-ISLAND.ps1"
if (Test-Path -LiteralPath $uninstaller) {
    Copy-Item -LiteralPath $uninstaller -Destination $InstallDir -Force
    $installed = Join-Path $InstallDir "Uninstall-ISLAND.ps1"
    $appKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\ISLAND"
    New-Item -Path $appKey -Force | Out-Null
    Set-ItemProperty -Path $appKey -Name "DisplayName" -Value "ISLAND"
    $version = (Get-Item -LiteralPath $exePath).VersionInfo
    Set-ItemProperty -Path $appKey -Name "DisplayVersion" -Value $version.FileVersion
    Set-ItemProperty -Path $appKey -Name "Publisher" -Value $version.CompanyName
    Set-ItemProperty -Path $appKey -Name "DisplayIcon" -Value $exePath
    Set-ItemProperty -Path $appKey -Name "InstallLocation" -Value $InstallDir
    Set-ItemProperty -Path $appKey -Name "UninstallString" -Value "powershell.exe -NoProfile -ExecutionPolicy Bypass -File `"$installed`" -InstallDir `"$InstallDir`""
    Set-ItemProperty -Path $appKey -Name "NoModify" -Value 1 -Type DWord
    Set-ItemProperty -Path $appKey -Name "NoRepair" -Value 1 -Type DWord
}

if ($LaunchAfterInstall) {
    Start-Process -FilePath $exePath -WorkingDirectory $InstallDir
    Write-Host "ISLAND launched."
}
