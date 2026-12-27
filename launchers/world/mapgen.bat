@echo off
rem Makes a map from a seed with tools/mapgen, checks it and exports it; prints its usage when given nothing.
rem args: generate|export|choices ...
call "%~dp0..\_shared\common.bat" || exit /b 1
if "%~1"=="" (
    "%UO_PYTHON%" "%UO_TOOLS%\mapgen\run.py" --help
) else (
    "%UO_PYTHON%" "%UO_TOOLS%\mapgen\run.py" %*
)
exit /b %ERRORLEVEL%
