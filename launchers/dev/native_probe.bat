@echo off
rem Native world-entry gate: starts the client (source play.bat or a packaged GUO.exe) on the dev shard and passes only when it logs ui probe ok and the window caption at login and at world entry; exit 0 only on pass.
rem args: --account LANE [--target source|release] [--exe GUO.exe] [--expect CAPTION] [--timeout SECONDS] [--out DIR] | --self-check
call "%~dp0..\_shared\common.bat" || exit /b 1
"%UO_PYTHON%" "%UO_TOOLS%\native_probe\run.py" %*
exit /b %ERRORLEVEL%
