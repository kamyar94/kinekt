@echo off
setlocal
rem Builds bin\KinectBridge.exe with the C# compiler that ships with the .NET Framework 4.
set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
set "KINECT=%KINECTSDK20_DIR%Assemblies\Microsoft.Kinect.dll"
if not exist "%KINECT%" set "KINECT=C:\Program Files\Microsoft SDKs\Kinect\v2.0_1409\Assemblies\Microsoft.Kinect.dll"
if not exist "%KINECT%" (
  echo Kinect for Windows SDK 2.0 not found. Install it first.
  exit /b 1
)
if not exist "%~dp0bin" mkdir "%~dp0bin"
"%CSC%" /nologo /optimize+ /platform:x64 /target:exe /out:"%~dp0bin\KinectBridge.exe" /reference:"%KINECT%" /reference:System.Drawing.dll "%~dp0KinectBridge.cs"
if errorlevel 1 exit /b 1
copy /y "%KINECT%" "%~dp0bin\" >nul
echo Built bin\KinectBridge.exe
