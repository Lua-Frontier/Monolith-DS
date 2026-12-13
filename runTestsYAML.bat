@echo off
setlocal
rem LuaM-start
pushd "%~dp0" || (pause & exit /b 1)
if not exist "Scripts\logs\" mkdir "Scripts\logs"
set "log=Scripts\logs\Content.YAMLLinter.log"

echo Running YAML linter, please wait...
echo Log: "%CD%\%log%"
dotnet run --project "Content.YAMLLinter\Content.YAMLLinter.csproj" -c DebugOpt -- NUnit.ConsoleOut=0 > "%log%" 2>&1
set "result=%errorlevel%"
if "%result%"=="0" (
    echo YAML check passed.
) else (
    echo YAML check failed. Exit code: %result%
    echo See "%CD%\%log%" for details.
)
popd
pause
exit /b %result%
rem LuaM-end
