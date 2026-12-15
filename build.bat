@echo off
chcp 65001 >nul
cd /d "%~dp0"
set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%CSC%" (
  echo [오류] .NET Framework 4 컴파일러^(csc.exe^)를 찾지 못했습니다.
  pause
  exit /b 1
)
"%CSC%" /nologo /codepage:65001 /target:winexe /optimize+ /out:DeskFolder.exe /win32icon:src\app.ico /resource:src\app.ico,DeskFolder.app.ico /r:System.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Xml.dll /r:System.IO.Compression.dll src\*.cs
if errorlevel 1 (
  echo [오류] 빌드에 실패했습니다.
  pause
  exit /b 1
)
echo.
echo 빌드 완료: %~dp0DeskFolder.exe
pause
