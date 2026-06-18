@echo off
REM Builds CallistoFOV.exe using the C# compiler that ships with Windows.
REM No SDK or downloads required. Double-click this file to rebuild.

set "CSC=C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
set "FXDIR=C:\Windows\Microsoft.NET\Framework64\v4.0.30319"

"%CSC%" /nologo /platform:x64 /target:winexe /optimize+ /out:CallistoFOV.exe ^
 /reference:"%FXDIR%\System.dll" ^
 /reference:"%FXDIR%\System.Windows.Forms.dll" ^
 /reference:"%FXDIR%\System.Drawing.dll" ^
 Program.cs

if %ERRORLEVEL%==0 (
  echo.
  echo Build OK: CallistoFOV.exe
) else (
  echo.
  echo Build FAILED.
)
pause
