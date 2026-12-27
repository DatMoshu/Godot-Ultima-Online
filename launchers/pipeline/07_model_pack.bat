@echo off
rem Builds or checks a pack of 3D models for the 3D views, without any UO picture in it.
rem args: build --sources FILE --out PACK.zip, choices --review DB --out FILE, or check PACK.zip
REM ============================================================================
REM  PIPELINE STEP 07 (optional) - a model pack for the 3D views (ADR-0062).
REM  The client paints the models from the player's own UO files. The install is
REM  only read, for the size and the outline of each piece of art.
REM
REM  See tools\model_pack\README.md and docs\data_formats.md section 62.
REM ============================================================================
call "%~dp0..\_shared\common.bat" || exit /b 1
"%UO_PYTHON%" "%UO_TOOLS%\model_pack\run.py" %*
exit /b %ERRORLEVEL%
