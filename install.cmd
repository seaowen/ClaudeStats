@echo off
rem ClaudeStats green installer launcher (plain text script, no embedded executables)
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0install.ps1" %*
if errorlevel 1 (
  echo.
  echo Install failed. See messages above.
) else (
  echo.
  echo Done.
)
pause
