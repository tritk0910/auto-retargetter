@echo off
rem Double-click to build into out\app and start the app. Arguments go to build.ps1 (e.g. build.bat -Test -Zip 0.3.0).
if "%~1"=="" (
    powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0build.ps1" -Run
) else (
    powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0build.ps1" %*
)
if errorlevel 1 pause
