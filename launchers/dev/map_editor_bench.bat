@echo off
rem Measures how fast the editor's World tab is on a fixed course (frame times, input and edit latency, jumps), one arm, pace and zoom per run; shows the editor window on top for a few minutes.
rem args: --arm shipped|optimised --pace shipped|open --zoom 1.0|0.5|0.4 --out FOLDER
REM ============================================================================
REM    map_editor_bench.bat --arm shipped --zoom 1.0 --out FOLDER --cover-screen
REM    map_editor_bench.bat --arm optimised --pace open --out FOLDER --cover-screen
REM  See tools\map_editor_bench\README.md.
REM ============================================================================
call "%~dp0..\_shared\common.bat" || exit /b 1
"%UO_PYTHON%" "%UO_TOOLS%\map_editor_bench\run.py" %*
exit /b %ERRORLEVEL%
