@echo off
setlocal
set "FW=%windir%\Microsoft.NET\Framework64\v4.0.30319"
if not exist "%FW%\csc.exe" set "FW=%windir%\Microsoft.NET\Framework\v4.0.30319"
"%FW%\csc.exe" /nologo /target:winexe /optimize+ /out:"%~dp0SubtitlePusher.exe" ^
  /r:"%FW%\System.Windows.Forms.dll" ^
  /r:"%FW%\System.Drawing.dll" ^
  /r:"%FW%\System.IO.Compression.dll" ^
  /r:"%FW%\System.IO.Compression.FileSystem.dll" ^
  "%~dp0SubtitlePusher.cs"
if errorlevel 1 (
  echo Build failed.
  pause
  exit /b 1
)
echo Built SubtitlePusher.exe
