@echo off
rem Checks which optional files of the UOHD 3D views are installed and valid, or builds straight walls for them from your own UO art.
rem args: check, or build [--out DIR], or sample --out DIR
REM ============================================================================
REM  PIPELINE STEP 06 (optional) - files for the UOHD 3D views (ADR-0062).
REM  The views work without any of them. The install is only read. What build
REM  makes is your own UO data, in your workspace: never commit or share it.
REM
REM    06_uohd_assets.bat            what is installed, and is it usable
REM    06_uohd_assets.bat build      world models: walls, windows and doors
REM
REM  See docs\uohd_views.md and tools\uohd_assets\README.md.
REM ============================================================================
call "%~dp0..\_shared\common.bat" || exit /b 1
"%UO_PYTHON%" "%UO_TOOLS%\uohd_assets\run.py" %*
exit /b %ERRORLEVEL%
