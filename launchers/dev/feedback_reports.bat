@echo off
rem Lists in-game feedback reports and turns new ones into visual-review pages.
rem args: list [--dir DIR] [--new] | triage [--dir DIR] [--review-tool RUN_PY] [--out-root DIR]
call "%~dp0..\_shared\common.bat" || exit /b 1
"%UO_PYTHON%" "%UO_TOOLS%\feedback_reports\run.py" %*
exit /b %ERRORLEVEL%
