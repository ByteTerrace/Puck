@echo off
setlocal
set "PATH=%ProgramFiles(x86)%\Microsoft Visual Studio\Installer;%PATH%"
call "%ProgramFiles%\Microsoft Visual Studio\18\Enterprise\Common7\Tools\VsDevCmd.bat" -no_logo -arch=x64 || exit /b 1
cd /d "%~dp0out"
if "%1"=="dxcheck" (
    cl /O2 /MD /EHsc /I"%VULKAN_SDK%\Include" ..\dxcheck.cpp "%VULKAN_SDK%\Lib\dxcompiler.lib"
    exit /b
)
set flags=/std:c11 /Zc:preprocessor /O2 /DNDEBUG /MD /DSKD_SHARED /DSKD_BUILDING /I. /Isrc\src\lib\shokado /Isrc\src\bin
if "%1"=="link" goto link
cl %flags% /c ..\library.c src\src\bin\skd_host.c || exit /b 1
:link
cl %flags% /LD ..\bridge.c library.obj skd_host.obj /Fe:probe.dll
