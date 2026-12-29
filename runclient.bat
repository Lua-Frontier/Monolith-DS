@echo off
setlocal
pushd "%~dp0RobustToolbox\bin\Client" || exit /b 1
Robust.Client.exe %*
set "result=%errorlevel%"
popd
exit /b %result%
