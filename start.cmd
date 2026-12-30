@echo off
cd /d "%~dp0"
if not defined EIKO_PYTHON set "EIKO_PYTHON=%LocalAppData%\Programs\Python\Python310\python.exe"
"%EIKO_PYTHON%" -B launch.py --open
if errorlevel 1 pause
