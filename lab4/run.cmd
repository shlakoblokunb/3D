@echo off
cd /d "%~dp0"
"%ProgramFiles%\dotnet\dotnet.exe" run --project Lab4.csproj -- %*
if errorlevel 1 pause
