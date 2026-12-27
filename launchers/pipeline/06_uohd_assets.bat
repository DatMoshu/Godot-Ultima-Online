@echo off
rem Checks which optional files of the UOHD 3D views are installed and valid.
rem args: check, or sample --out DIR
REM ============================================================================
REM  PIPELINE STEP 06 (optional) - files for the UOHD 3D views (ADR-0062).
REM  The views work without any of them. The install is only read.
REM
REM    06_uohd_assets.bat            what is installed, and is it usable
REM
REM  See docs\uohd_views.md and tools\uohd_assets\README.md.
REM ============================================================================
call "%~dp0..\_shared\common.bat" || exit /b 1
"%UO_PYTHON%" "%UO_TOOLS%\uohd_assets\run.py" %*
exit /b %ERRORLEVEL%
