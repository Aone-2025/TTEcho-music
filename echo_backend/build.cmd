@echo off
rem Portable wrapper: builds EchoBackend.exe via build.ps1.
rem Requires PowerShell and a .NET Framework 4.x C# compiler (Roslyn or the in-box csc.exe).
setlocal
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0build.ps1" %*
exit /b %ERRORLEVEL%
