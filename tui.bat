@echo off
setlocal
chcp 65001 >nul

set "ROOT=%~dp0"
if "%ROOT:~-1%"=="\" set "ROOT=%ROOT:~0,-1%"

set "OUTDIR=%ROOT%\work\bin"
set "EXE=%OUTDIR%\Base11.exe"
set "STAMP=%OUTDIR%\sources.stamp"
set "CUR_STAMP=%TEMP%\base11_sources.stamp"

set "SRC_LIST="
set "SRC_LIST=%SRC_LIST% "%ROOT%\src\native\Common\ManifestModels.cs""
set "SRC_LIST=%SRC_LIST% "%ROOT%\src\native\Common\ProcessHelper.cs""
set "SRC_LIST=%SRC_LIST% "%ROOT%\src\native\Common\ConsoleUi.cs""
set "SRC_LIST=%SRC_LIST% "%ROOT%\src\native\Base11Builder\BuildContext.cs""
set "SRC_LIST=%SRC_LIST% "%ROOT%\src\native\Base11Builder\ProfileService.cs""
set "SRC_LIST=%SRC_LIST% "%ROOT%\src\native\Base11Builder\EnvironmentService.cs""
set "SRC_LIST=%SRC_LIST% "%ROOT%\src\native\Base11Builder\ImageService.cs""
set "SRC_LIST=%SRC_LIST% "%ROOT%\src\native\Base11Builder\RegistryService.cs""
set "SRC_LIST=%SRC_LIST% "%ROOT%\src\native\Base11Builder\TweaksService.cs""
set "SRC_LIST=%SRC_LIST% "%ROOT%\src\native\Base11Builder\IsoService.cs""
set "SRC_LIST=%SRC_LIST% "%ROOT%\src\native\Base11Builder\TuiApp.cs""
set "SRC_LIST=%SRC_LIST% "%ROOT%\src\native\Base11Builder\Program.cs""

(for %%F in (%SRC_LIST%) do @echo %%~fF^|%%~tF^|%%~zF) > "%CUR_STAMP%"

set "NEED_BUILD=0"
if not exist "%EXE%" set "NEED_BUILD=1"
if not exist "%STAMP%" set "NEED_BUILD=1"
if /I "%~1"=="--rebuild" (
    set "NEED_BUILD=1"
    shift
)

if "%NEED_BUILD%"=="0" (
    fc /b "%STAMP%" "%CUR_STAMP%" >nul 2>&1 || set "NEED_BUILD=1"
)

if "%NEED_BUILD%"=="0" goto :run

set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%CSC%" (
    echo [ERROR] Built-in .NET Framework 4.x csc.exe not found.
    echo         Install .NET Framework 4.8: https://dotnet.microsoft.com/download/dotnet-framework/net48
    pause
    exit /b 1
)

set "ICON_ARG="
if exist "%ROOT%\assets\base11.ico" set "ICON_ARG=/win32icon:"%ROOT%\assets\base11.ico""

if not exist "%OUTDIR%" mkdir "%OUTDIR%"
echo [base11] Compiling Base11.exe ^(source changed or missing^)...
"%CSC%" /nologo /utf8output /optimize+ /platform:x64 /target:exe /out:"%EXE%" %ICON_ARG% ^
    /reference:System.dll ^
    /reference:System.Core.dll ^
    /reference:System.Xml.dll ^
    /reference:System.Runtime.Serialization.dll ^
    %SRC_LIST%

if errorlevel 1 (
    echo [ERROR] Compilation of Base11.exe failed.
    pause
    exit /b 1
)

copy /y "%CUR_STAMP%" "%STAMP%" >nul

:run
if exist "%CUR_STAMP%" del /q "%CUR_STAMP%" >nul 2>&1
"%EXE%" %1 %2 %3 %4 %5 %6 %7 %8 %9
exit /b %ERRORLEVEL%
