@echo off
setlocal
cd /d "%~dp0"
python -B tools\build_desktop.py %*
set "result=%errorlevel%"
if "%result%"=="0" echo ZIPs are in "%CD%\Builds\Releases"
if not "%result%"=="0" echo Build failed. Check the logs in "%CD%\Builds".
if "%~1"=="" pause
exit /b %result%
