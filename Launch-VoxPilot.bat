@echo off
cd /d "%~dp0"
set "EXE=desktop\bin\Release\net9.0-windows\VoxPilot.exe"
if not exist "%EXE%" (
  echo Building native VoxPilot Windows Desktop App...
  dotnet build desktop\VoxPilot.Desktop.csproj -c Release
)
start "" "%EXE%" %*
