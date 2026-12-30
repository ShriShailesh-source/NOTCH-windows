# Builds dist\ISLAND-beta.zip: everything a tester needs, no developer tools required on their PC
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$out = Join-Path $root "dist\ISLAND-beta"
$zip = "$out.zip"

if (Test-Path $out) { Remove-Item -LiteralPath $out -Recurse -Force }

foreach ($project in "src\Island.App\Island.App.csproj", "src\Island.Bridge\Island.Bridge.csproj") {
    dotnet publish (Join-Path $root $project) -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -p:DebugType=None -p:PublishReadyToRun=true -o (Join-Path $out "app")
    if ($LASTEXITCODE -ne 0) { throw "Build failed: $project" }
}

Copy-Item (Join-Path $root "installer\Install-ISLAND.ps1"), (Join-Path $root "installer\Uninstall-ISLAND.ps1"), (Join-Path $root "installer\README.txt") $out
Set-Content (Join-Path $out "Install.bat") -Encoding ascii -Value @(
    '@echo off',
    'powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0Install-ISLAND.ps1" -LaunchAfterInstall',
    'pause')
Set-Content (Join-Path $out "Uninstall.bat") -Encoding ascii -Value @(
    '@echo off',
    'powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0Uninstall-ISLAND.ps1"',
    'pause')

Compress-Archive -Path (Join-Path $out "*") -DestinationPath $zip -Force
Write-Host "Ready to share: $zip" -ForegroundColor Green
