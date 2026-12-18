@echo off
rem Captures the GUO editor in a window and writes an offline review page.
rem args: --out <dir> | --merge-only <dir> | --no-build
call "%~dp0..\_shared\common.bat" || exit /b 1
"%UO_PYTHON%" "%UO_TOOLS%\editor_screens\run.py" %*
exit /b %ERRORLEVEL%
