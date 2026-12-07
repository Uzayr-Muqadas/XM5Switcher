@echo off
cd /d "%~dp0"
taskkill /im XM5Switcher.exe /f >nul 2>&1
timeout /t 1 >nul
echo Building XM5Switcher...
dotnet build -nologo -v q > build-log.txt 2>&1
set RC=%ERRORLEVEL%
type build-log.txt
if not "%RC%"=="0" (echo. & echo Build failed. & pause & exit /b %RC%)
echo Build OK, starting tray app...
start "" "bin\Debug\net6.0-windows10.0.19041.0\XM5Switcher.exe"
timeout /t 3 >nul
