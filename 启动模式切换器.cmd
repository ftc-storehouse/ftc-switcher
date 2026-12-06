@echo off
chcp 65001 >nul
set "INSTALLED=%LOCALAPPDATA%\Programs\FtcSwitcher\FtcSwitcher.exe"
set "LOCAL=%~dp0artifacts\win-x64\FtcSwitcher.exe"
if exist "%INSTALLED%" (
  start "" "%INSTALLED%"
  exit /b 0
)
if exist "%LOCAL%" (
  start "" "%LOCAL%"
  exit /b 0
)
echo 未找到 FtcSwitcher.exe，请先运行：powershell -ExecutionPolicy Bypass -File "%~dp0scripts\Publish-Local.ps1"
pause
exit /b 1
