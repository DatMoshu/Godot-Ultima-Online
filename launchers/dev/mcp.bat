@echo off
rem Runs the client with its loopback automation MCP on GUO_MCP_PORT (token in GUO_MCP_TOKEN) and stays in the foreground until the client exits.
rem args: --headless
setlocal
REM Opt-in agent-controlled GUO. Set the same port/token in the MCP client.
call "%~dp0..\_shared\common.bat" || exit /b 1
if not defined GUO_MCP_PORT (
    echo [mcp] Set GUO_MCP_PORT to an unused local port, e.g. 18670.
    exit /b 1
)
if not defined GUO_MCP_TOKEN (
    echo [mcp] Set GUO_MCP_TOKEN to a random secret of at least 32 characters.
    exit /b 1
)
set "GUO_MCP_DISPLAY=hidden"
if /I "%~1"=="--headless" (
    set "GUO_MCP_DISPLAY=logic"
    shift
)
set "GUO_MCP_ARGS="
:parse
if "%~1"=="" goto run
set "GUO_MCP_ARGS=%GUO_MCP_ARGS% %1"
shift
goto parse
:run
"%UO_PYTHON%" "%UO_TOOLS%\guo\client.py" --what "mcp: an agent drives the client" --display %GUO_MCP_DISPLAY% -- --no-focus --silent %GUO_MCP_ARGS%
exit /b %ERRORLEVEL%
