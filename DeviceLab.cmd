@echo off
setlocal
for %%I in (pwsh.exe) do set "labShell=%%~$PATH:I"
if not defined labShell set "labShell=%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe"
"%labShell%" -NoLogo -NoProfile -File "%~dp0scripts\DeviceLab\Run.ps1" %*
set "rc=%errorlevel%"
if not "%rc%"=="0" if "%~1"=="" pause
exit /b %rc%
