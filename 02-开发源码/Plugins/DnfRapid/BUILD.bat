@echo off
rem Build DnfRapid.dll and RapidInputHelper.exe into out\.
setlocal
set "here=%~dp0"
set "vswhere=%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe"
for /f "usebackq delims=" %%I in (`"%vswhere%" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set "vs=%%I"
if not defined vs (echo Visual Studio with C++ tools not found & exit /b 1)
call "%vs%\VC\Auxiliary\Build\vcvars64.bat" >nul || exit /b 1
if not exist "%here%out" mkdir "%here%out"
pushd "%here%out"
cl /nologo /O2 /LD /EHsc /std:c++17 /utf-8 /W3 /DUNICODE /D_UNICODE "%here%DnfRapid.cpp" /Fe:DnfRapid.dll /link user32.lib kernel32.lib imm32.lib
set "rc=%errorlevel%"
if "%rc%"=="0" cl /nologo /O2 /EHsc /std:c++17 /utf-8 /W3 /DUNICODE /D_UNICODE "%here%RapidInputHelper.cpp" /Fe:RapidInputHelper.exe /link user32.lib kernel32.lib /SUBSYSTEM:WINDOWS /ENTRY:wmainCRTStartup
if "%rc%"=="0" set "rc=%errorlevel%"
del /q *.obj *.exp *.lib 2>nul
popd
exit /b %rc%
