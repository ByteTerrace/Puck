@echo off
setlocal
call "%ProgramFiles%\Microsoft Visual Studio\18\Enterprise\Common7\Tools\VsDevCmd.bat" -no_logo -arch=x64 || exit /b 1
cd /d "%~dp0out"
set flags=/std:c11 /Zc:preprocessor /O2 /DNDEBUG /MD /DSKD_SHARED /DSKD_BUILDING /I. /Isrc\src\lib\shokado /Isrc\src\bin
if "%1"=="link" goto link
cl %flags% /c ..\library.c src\src\bin\skd_host.c || exit /b 1
:link
cl %flags% /LD ..\bridge.c library.obj skd_host.obj /Fe:probe.dll
