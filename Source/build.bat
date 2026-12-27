@echo off
setlocal DisableDelayedExpansion
rem ============================================================
rem  V's Last.fm Scrobbler - build script
rem  Lives in <app>\Source\, builds <app>\V's Last.fm Scrobbler.exe
rem ============================================================
rem Everything below works with relative paths: a folder name with ! or % in it can't break anything then.
cd /d "%~dp0"
setlocal EnableDelayedExpansion
set "NAME=V's Last.fm Scrobbler.exe"
set "EXE=..\%NAME%"

echo.
echo  V's Last.fm Scrobbler - build
echo  -----------------------------

rem --- the new version is built in Source\out first; the old one stays untouched until that worked
if exist out rd /s /q out >nul 2>&1
md out >nul 2>&1

set FW=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319
if not exist "%FW%\csc.exe" set FW=%WINDIR%\Microsoft.NET\Framework\v4.0.30319
if not exist "%FW%\csc.exe" (
  echo  Could not find the .NET Framework 4 C# compiler. Enable ".NET Framework 4.8" in Windows Features.
  goto failed
)
set CSC=%FW%\csc.exe
set ICONOPT=/win32icon:icon.ico
if not exist icon.ico (
  echo  WARNING: Source\icon.ico is missing - building without the Last.fm icon.
  set ICONOPT=
)
rem --- the pixel font for the screens goes into the exe
set FONTOPT=/resource:PxPlus_ToshibaSat_8x16.ttf,screen.ttf
set SOURCES=VsLastfmScrobbler.cs Look.cs PixelFont.cs Sign.cs Safe.cs SmtcReader.cs Features.cs Social.cs Ui.cs Toast.cs History.cs Stats.cs Updater.cs AudioMeter.cs LocalPlays.cs LocalArt.cs
set COMMON=/nologo /target:winexe /platform:anycpu /optimize+ !ICONOPT! !FONTOPT! /out:"out\%NAME%" /r:System.dll /r:System.Core.dll /r:Microsoft.CSharp.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Xml.dll /r:System.Security.dll /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll

rem --- what the Windows media controls reader (Apple Music support) needs
set WINMD=%WINDIR%\System32\WinMetadata
if exist "%WINDIR%\Sysnative\WinMetadata" set WINMD=%WINDIR%\Sysnative\WinMetadata
set "PF86=%ProgramFiles(x86)%"
set FACADES=
for %%V in (v4.8.1 v4.8 v4.7.2 v4.7.1 v4.7 v4.6.2 v4.6.1 v4.6 v4.5.2 v4.5.1 v4.5) do (
  if not defined FACADES if exist "!PF86!\Reference Assemblies\Microsoft\Framework\.NETFramework\%%V\Facades\System.Runtime.dll" set "FACADES=!PF86!\Reference Assemblies\Microsoft\Framework\.NETFramework\%%V\Facades"
)
set SYSRUNTIME=
if exist "%FW%\System.Runtime.dll" set "SYSRUNTIME=%FW%\System.Runtime.dll"
if not defined SYSRUNTIME if defined FACADES set "SYSRUNTIME=%FACADES%\System.Runtime.dll"
set SMTCREFS=/r:"%WINMD%\Windows.Foundation.winmd" /r:"%WINMD%\Windows.Media.winmd" /r:"%WINMD%\Windows.UI.winmd" /r:"%WINMD%\Windows.Data.winmd"
if defined SYSRUNTIME set SMTCREFS=!SMTCREFS! /r:"!SYSRUNTIME!"

echo  Building with iTunes + Apple Music support...
"%CSC%" %COMMON% /define:SMTC;SMTCART !SMTCREFS! /r:"%WINMD%\Windows.Storage.winmd" %SOURCES% > build_log.txt 2>&1
if not errorlevel 1 (
  echo    OK.
  goto swap
)
rem --- the same without reading Apple Music's cover pictures
"%CSC%" %COMMON% /define:SMTC !SMTCREFS! %SOURCES% >> build_log.txt 2>&1
if not errorlevel 1 (
  echo    OK ^(without Apple Music's own covers, details in Source\build_log.txt^).
  goto swap
)

echo    That didn't compile on this PC ^(details in Source\build_log.txt^).
echo  Building with iTunes support only...
"%CSC%" %COMMON% %SOURCES% >> build_log.txt 2>&1
if errorlevel 1 (
  type build_log.txt
  echo.
  echo  Build FAILED - send me Source\build_log.txt.
  goto failed
)
echo    OK ^(Apple Music support NOT included - send me Source\build_log.txt^).
pause

:swap
if not exist "out\%NAME%" (
  echo  The new version is gone right after building it. Maybe an antivirus program removed it.
  goto failed
)
rem --- close a running copy so the .exe can be replaced
for %%F in ("%NAME%" VsLastfmScrobbler.exe AppleMusicScrobbler.exe iTunesScrobbler.exe) do taskkill /f /im %%F >nul 2>&1
set TRY=0
:again
move /y "out\%NAME%" "%EXE%" >nul 2>&1
if exist "out\%NAME%" (
  set /a TRY+=1
  if !TRY! lss 15 (
    ping -n 2 127.0.0.1 >nul
    goto again
  )
  echo  The old version can't be replaced. Exit the app from the tray icon, then run this again.
  goto failed
)
rd /s /q out >nul 2>&1

rem --- tidy up: files earlier versions left behind
for %%F in (VsLastfmScrobbler.exe VsLastfmScrobbler.cs SmtcReader.cs Features.cs Social.cs WrapPage.cs Ui.cs Toast.cs History.cs Friends.cs iTunesScrobbler.cs AppleMusicScrobbler.cs iTunesScrobbler.exe AppleMusicScrobbler.exe icon.ico build_log.txt build.bat) do (
  if exist "..\%%F" del "..\%%F" >nul 2>&1
)
for %%F in (WrapPage.cs Friends.cs VT323.ttf VT323-LICENSE.txt) do if exist %%F del %%F >nul 2>&1

echo.
echo  Starting V's Last.fm Scrobbler - look for the Last.fm icon in the tray.
cd ..
start "" "%NAME%"
ping -n 4 127.0.0.1 >nul
exit /b 0

:failed
rd /s /q out >nul 2>&1
if exist "%EXE%" (
  echo.
  echo  Your old version is still there and works as before.
  cd ..
  tasklist /fi "imagename eq %NAME%" 2>nul | find /i "%NAME%" >nul || start "" "%NAME%"
)
pause
exit /b 1
