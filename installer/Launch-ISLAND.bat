@echo off
setlocal
cd /d "%~dp0"
if exist "%~dp0app\ISLAND.exe" (
    start "" "%~dp0app\ISLAND.exe"
) else if exist "%~dp0ISLAND.exe" (
    start "" "%~dp0ISLAND.exe"
) else (
    echo ISLAND.exe was not found.
    pause
)
