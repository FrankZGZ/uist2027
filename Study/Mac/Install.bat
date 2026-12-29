@echo off
rem Windows version of Install.command. Installs the APK on one USB-connected Quest 3 or Quest Pro.
setlocal
cd /d "%~dp0"
if "%UNITY_ROOT%"=="" set "UNITY_ROOT=C:\Program Files\Unity\Hub\Editor\6000.0.46f1"
set "ADB=%UNITY_ROOT%\Editor\Data\PlaybackEngines\AndroidPlayer\SDK\platform-tools\adb.exe"
if not exist Quest3-SIID.apk (
  echo Run Build.bat first.
  exit /b 1
)
"%ADB%" devices
"%ADB%" -d get-state | findstr /x "device" >nul
if errorlevel 1 (
  echo Connect exactly one headset by USB, enable developer mode, and allow USB debugging in the headset.
  exit /b 1
)
for /f "delims=" %%m in ('"%ADB%" -d shell getprop ro.product.model') do set "MODEL=%%m"
echo Device model: %MODEL%
echo %MODEL% | findstr /i /c:"Quest 3" /c:"Quest Pro" >nul
if errorlevel 1 (
  echo Not a Quest 3 or Quest Pro. Stopping.
  exit /b 1
)
echo %MODEL% | findstr /i /c:"Quest Pro" >nul && echo Quest Pro: dry runs only. Elbow angle is estimated from hand position and is not valid for real data.
"%ADB%" -d install -r Quest3-SIID.apk
echo Done. Open "Quest 3 Elbow Study" in the headset, then run Start.bat.
