@echo off
setlocal
set "ARCA_ROOT=%~dp0.."
set "ARCA_VSWHERE=%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe"
if not exist "%ARCA_VSWHERE%" (
    echo Visual Studio Installer and the x64 C++ build tools are required.
    exit /b 1
)
for /f "usebackq delims=" %%I in (`"%ARCA_VSWHERE%" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set "ARCA_VS=%%I"
if not defined ARCA_VS (
    echo No Visual Studio installation with the x64 C++ build tools was found.
    exit /b 1
)
call "%ARCA_VS%\VC\Auxiliary\Build\vcvars64.bat"
if errorlevel 1 exit /b 1
set "ARCA_LAB=%ARCA_ROOT%\artifacts\vm-debug"
if not exist "%ARCA_LAB%\lab" mkdir "%ARCA_LAB%\lab"
cl /nologo /std:c++17 /utf-8 /W4 /WX /O2 /MT /EHsc "%ARCA_ROOT%\tests\Arca.EnvironmentLab\StateProbe.cpp" /Fo"%ARCA_LAB%\StateProbe.obj" /Fe"%ARCA_LAB%\lab\Arca.StateProbe.exe" /link /SUBSYSTEM:WINDOWS shell32.lib advapi32.lib user32.lib
exit /b %errorlevel%
