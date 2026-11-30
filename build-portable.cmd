@echo off
setlocal
cd /d "%~dp0"
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0build-portable.ps1" %*
if errorlevel 1 exit /b 1
echo.
echo Portable build is ready in dist\AnonymizerPortable-win-x64
