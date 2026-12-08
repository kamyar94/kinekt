@echo off
rem Starts the Kinect Live bridge in its own window and opens the page in the default browser.
rem Extra arguments go to the bridge, for example: "Start Kinect Live.cmd" --lan   or   --port 18500
cd /d "%~dp0"
if not exist "bin\KinectBridge.exe" call build.cmd || (pause & exit /b 1)
start "Kinect Live bridge" "bin\KinectBridge.exe" %*
timeout /t 1 /nobreak >nul
start "" "http://127.0.0.1:18492/"
