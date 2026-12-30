@echo off
rem Builds the Godot project's C# assemblies headless, without opening the editor, and prints the compiler output.
REM Builds the Godot project's C# assemblies without opening the editor.
REM This is the fast "does it still compile" check.
call "%~dp0..\_shared\common.bat" || exit /b 1
where dotnet >nul 2>nul
if errorlevel 1 (
    echo [build] FATAL: dotnet SDK not found on PATH. Install the .NET 10.0 SDK and .NET 8.0 runtime, then retry. 1>&2
    exit /b 1
)
echo [build] Building C# assemblies for %UO_GODOT_PROJECT%
"%UO_PYTHON%" "%UO_TOOLS%\guo\build_guard.py" --timeout "%UO_BUILD_TIMEOUT%" -- "%GODOT_CONSOLE%" --headless --path "%UO_GODOT_PROJECT%" --build-solutions --quit
exit /b %ERRORLEVEL%
