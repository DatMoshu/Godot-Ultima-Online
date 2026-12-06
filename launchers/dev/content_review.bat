@echo off
rem Captures GUO-only gumps and world content in one client session, checks each picture and prints pass, fail or blocked per case.
rem args: check, list, case ID --account NAME, batch --account NAME, approve ID --verdict V --by NAME --note TEXT, gallery --out DIR
call "%~dp0..\_shared\common.bat" || exit /b 1
"%UO_PYTHON%" "%UO_TOOLS%\content_reviewun.py" %*
exit /b %ERRORLEVEL%
