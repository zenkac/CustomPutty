@echo off
rem Read-only JSON command line for scripts and AI agents. Waits for EquipLink and returns its exit code.
"%~dp0EquipLink.exe" --cli %*
exit /b %ERRORLEVEL%
