@echo off
rem Builds town buildings from specs with your UO client's tiles (tools/buildings); prints its usage when given nothing.
rem args: list|build|sheet|put|parts ...
call "%~dp0..\_shared\common.bat" || exit /b 1
if "%~1"=="" (
    "%UO_PYTHON%" "%UO_TOOLS%\buildings\run.py" --help
) else (
    "%UO_PYTHON%" "%UO_TOOLS%\buildings\run.py" %*
)
exit /b %ERRORLEVEL%
