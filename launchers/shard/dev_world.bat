@echo off
rem Makes, resets, starts and reports the private dev world (populated shard, ready accounts, snapshot) and leases its accounts.
rem args: make [--force] | reset | status | start | stop | account lease/release/list | run "what" [-- client args]
call "%~dp0..\_shared\common.bat" || exit /b 1
"%UO_PYTHON%" "%UO_TOOLS%\dev_world\run.py" %*
exit /b %ERRORLEVEL%
