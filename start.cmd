@echo off
setlocal
powershell.exe -NoProfile -NonInteractive -File "%~dp0client\Desktop.ps1" -Action Open
if errorlevel 1 (
  pause
  exit /b 1
)
