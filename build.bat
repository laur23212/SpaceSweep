@echo off
rem Builds SpaceSweep.exe with the C# compiler that ships with Windows (.NET Framework 4.x).
rem No Visual Studio or downloads needed. Double-click this file, or run: build.bat
setlocal
cd /d "%~dp0"

set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%CSC%" (
  echo Could not find the .NET Framework 4 compiler ^(csc.exe^).
  echo It is part of Windows 10 and 11. On older systems install .NET Framework 4.8.
  set ERR=1
  goto :end
)

"%CSC%" /nologo /target:winexe /optimize+ /platform:anycpu ^
  /out:SpaceSweep.exe ^
  /win32manifest:src\app.manifest ^
  /win32icon:src\app.ico ^
  /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:Microsoft.VisualBasic.dll /r:System.Web.Extensions.dll ^
  src\*.cs
set ERR=%ERRORLEVEL%

if "%ERR%"=="0" (
  echo.
  echo Built SpaceSweep.exe
) else (
  echo.
  echo Build failed.
)

:end
if /i not "%1"=="nopause" pause
exit /b %ERR%
