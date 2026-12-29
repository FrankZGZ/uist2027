@echo off
rem Windows version of Build.command. Builds Quest3-SIID.apk with Unity 6000.0.46f1.
setlocal
cd /d "%~dp0"
if "%UNITY_ROOT%"=="" set "UNITY_ROOT=C:\Program Files\Unity\Hub\Editor\6000.0.46f1"
set "EDITOR=%UNITY_ROOT%\Editor\Unity.exe"
set "PROJECT=%~dp0..\..\5_APIs\2_Unity_API"
if not exist "%EDITOR%" (
  echo Unity 6000.0.46f1 not found. Install it with Android Build Support in Unity Hub.
  exit /b 1
)
rem Java cannot open loopback sockets under a short 8.3 TEMP path, so use a plain one.
if not exist "%USERPROFILE%\jtmp" mkdir "%USERPROFILE%\jtmp"
set "TEMP=%USERPROFILE%\jtmp"
set "TMP=%USERPROFILE%\jtmp"
set "JAVA_TOOL_OPTIONS=-Djdk.net.unixdomain.tmpdir=%USERPROFILE%\jtmp"
echo Building. First run may take several minutes. Log: %~dp0Build.log
"%EDITOR%" -batchmode -nographics -quit -projectPath "%PROJECT%" -buildTarget Android -executeMethod QuestProElbowSetup.BuildBatch -elbowApk "%~dp0Quest3-SIID.apk" -logFile "%~dp0Build.log"
findstr /c:"ELBOW_APK_BUILD_SUCCEEDED" Build.log >nul
if errorlevel 1 (
  echo Build failed. See Build.log.
  findstr /i /c:"no valid unity editor license" Build.log >nul && echo Sign in to Unity Hub and activate a license, then retry.
  exit /b 1
)
echo Build succeeded: %~dp0Quest3-SIID.apk
