@echo off
rem Windows version of Start.command. Opens the local operator console.
cd /d "%~dp0"
set "PY=%USERPROFILE%\anaconda3\python.exe"
if not exist "%PY%" set "PY=python"
"%PY%" console.py %*
pause
