@echo off
setlocal
set "LIB="
for /f "usebackq tokens=*" %%i in (`"%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set "vsroot=%%i"
if not defined vsroot exit /b 2
call "%vsroot%\VC\Auxiliary\Build\vcvars64.bat" >nul || exit /b 3
cl /nologo /std:c++20 /utf-8 /O2 /EHsc /MT /W4 /guard:cf /DUNICODE /D_UNICODE /I"%~1\include" /Fo"%~2\Sigua.obj" /Fe"%~2\Desktop48.Sigua.exe" "%~dp0Sigua.cpp" "%~1\x64\WebView2LoaderStatic.lib" user32.lib ole32.lib shlwapi.lib version.lib advapi32.lib shell32.lib /link /SUBSYSTEM:WINDOWS /DYNAMICBASE /NXCOMPAT /GUARD:CF
if errorlevel 1 exit /b %errorlevel%
cl /nologo /std:c++20 /utf-8 /O2 /EHsc /MT /W4 /guard:cf /DUNICODE /D_UNICODE /Fo"%~2\Voice.obj" /Fe"%~2\Desktop48.Voice.exe" "%~dp0Voice.cpp" ole32.lib mfplat.lib mfreadwrite.lib mfuuid.lib /link /SUBSYSTEM:WINDOWS /DYNAMICBASE /NXCOMPAT /GUARD:CF
exit /b %errorlevel%

