@echo off
setlocal DisableDelayedExpansion
rem ExplorerAudioTools: per-user native COM Explorer verbs (single + multi-selection).
rem Keep this installer in the repository root, next to src\.
set "EAT_PUBLISH=%~dp0src\ExplorerAudioTools\bin\Release\net10.0-windows\win-x64\publish"
set "EAT_EXE=%EAT_PUBLISH%\ExplorerAudioTools.exe"
set "EAT_BRIDGE=%EAT_PUBLISH%\ExplorerAudioTools.ShellBridge.dll"
set "EAT_CLSID_RENAME={C78FFB2A-2CEB-475C-92D9-F86A59C10674}"
set "EAT_CLSID_TAGS={B8A64E28-7451-47C8-86DA-8E94E761D0C1}"
set "EAT_CLSID_GROOVECLEAN={3EC8C82A-B333-464E-9C6F-FE464102E91D}"
set "EAT_CLSID_CONVERT={04EBE557-A07A-4563-BE09-D041EA36A030}"
set "EAT_MENU=HKCU\Software\Classes\SystemFileAssociations\.mp3\shell\ExplorerAudioTools"

if not exist "%EAT_EXE%" (
    echo ERROR: C# executable missing. Run dotnet publish first.
    pause
    exit /b 1
)
if not exist "%EAT_BRIDGE%" (
    echo ERROR: Native COM bridge DLL missing. Run Build-ShellBridge.cmd first.
    pause
    exit /b 1
)

rem All CLSIDs are implemented by the same unmanaged ShellBridge DLL.
reg add "HKCU\Software\Classes\CLSID\%EAT_CLSID_RENAME%\InprocServer32" /ve /t REG_SZ /d "%EAT_BRIDGE%" /f >nul || goto :fail
reg add "HKCU\Software\Classes\CLSID\%EAT_CLSID_RENAME%\InprocServer32" /v ThreadingModel /t REG_SZ /d "Apartment" /f >nul || goto :fail
reg add "HKCU\Software\Classes\CLSID\%EAT_CLSID_TAGS%\InprocServer32" /ve /t REG_SZ /d "%EAT_BRIDGE%" /f >nul || goto :fail
reg add "HKCU\Software\Classes\CLSID\%EAT_CLSID_TAGS%\InprocServer32" /v ThreadingModel /t REG_SZ /d "Apartment" /f >nul || goto :fail

reg add "HKCU\Software\Classes\CLSID\%EAT_CLSID_GROOVECLEAN%\InprocServer32" /ve /t REG_SZ /d "%EAT_BRIDGE%" /f >nul || goto :fail
reg add "HKCU\Software\Classes\CLSID\%EAT_CLSID_GROOVECLEAN%\InprocServer32" /v ThreadingModel /t REG_SZ /d "Apartment" /f >nul || goto :fail

reg add "HKCU\Software\Classes\CLSID\%EAT_CLSID_CONVERT%\InprocServer32" /ve /t REG_SZ /d "%EAT_BRIDGE%" /f >nul || goto :fail
reg add "HKCU\Software\Classes\CLSID\%EAT_CLSID_CONVERT%\InprocServer32" /v ThreadingModel /t REG_SZ /d "Apartment" /f >nul || goto :fail

rem Recreate ONLY our own context-menu subtree. Numeric verb prefixes preserve the order.
rem Append future commands with the next number; never renumber existing commands.
reg delete "%EAT_MENU%" /f >nul 2>nul
reg add "%EAT_MENU%" /v MUIVerb /t REG_SZ /d "ExplorerAudioTools" /f >nul || goto :fail
reg add "%EAT_MENU%" /v SubCommands /t REG_SZ /d "" /f >nul || goto :fail
reg add "%EAT_MENU%" /v MultiSelectModel /t REG_SZ /d "Player" /f >nul || goto :fail

set "EAT_RENAME=%EAT_MENU%\shell\01_RenameFromTags"
reg add "%EAT_RENAME%" /v MUIVerb /t REG_SZ /d "<- Tags (rename)" /f >nul || goto :fail
reg add "%EAT_RENAME%" /v MultiSelectModel /t REG_SZ /d "Player" /f >nul || goto :fail
reg add "%EAT_RENAME%\command" /v DelegateExecute /t REG_SZ /d "%EAT_CLSID_RENAME%" /f >nul || goto :fail

set "EAT_TAGS=%EAT_MENU%\shell\02_TagsFromFilename"
reg add "%EAT_TAGS%" /v MUIVerb /t REG_SZ /d "-> Tags (write)" /f >nul || goto :fail
reg add "%EAT_TAGS%" /v MultiSelectModel /t REG_SZ /d "Player" /f >nul || goto :fail
reg add "%EAT_TAGS%\command" /v DelegateExecute /t REG_SZ /d "%EAT_CLSID_TAGS%" /f >nul || goto :fail

rem Same native command for both file types; metadata operations remain MP3-only.
set "EAT_WAV_MENU=HKCU\Software\Classes\SystemFileAssociations\.wav\shell\ExplorerAudioTools"
reg delete "%EAT_WAV_MENU%" /f >nul 2>nul
reg add "%EAT_WAV_MENU%" /v MUIVerb /t REG_SZ /d "ExplorerAudioTools" /f >nul || goto :fail
reg add "%EAT_WAV_MENU%" /v SubCommands /t REG_SZ /d "" /f >nul || goto :fail
reg add "%EAT_WAV_MENU%" /v MultiSelectModel /t REG_SZ /d "Player" /f >nul || goto :fail

for %%M in ("%EAT_MENU%" "%EAT_WAV_MENU%") do (
    reg add "%%~M\shell\03_GrooveClean" /v MUIVerb /t REG_SZ /d "GrooveClean - Remove vinyl noise" /f >nul || goto :fail
    reg add "%%~M\shell\03_GrooveClean" /v MultiSelectModel /t REG_SZ /d "Player" /f >nul || goto :fail
    reg add "%%~M\shell\03_GrooveClean\command" /v DelegateExecute /t REG_SZ /d "%EAT_CLSID_GROOVECLEAN%" /f >nul || goto :fail
)

rem Convert to MP3 is the fourth command. WAV keeps GrooveClean above it.
rem On FLAC and AIFF files, only the conversion command is available.
for %%E in (.flac .aif .aiff) do (
    reg delete "HKCU\Software\Classes\SystemFileAssociations\%%E\shell\ExplorerAudioTools" /f >nul 2>nul
    reg add "HKCU\Software\Classes\SystemFileAssociations\%%E\shell\ExplorerAudioTools" /v MUIVerb /t REG_SZ /d "ExplorerAudioTools" /f >nul || goto :fail
    reg add "HKCU\Software\Classes\SystemFileAssociations\%%E\shell\ExplorerAudioTools" /v SubCommands /t REG_SZ /d "" /f >nul || goto :fail
    reg add "HKCU\Software\Classes\SystemFileAssociations\%%E\shell\ExplorerAudioTools" /v MultiSelectModel /t REG_SZ /d "Player" /f >nul || goto :fail
)
for %%E in (.wav .flac .aif .aiff) do (
    reg add "HKCU\Software\Classes\SystemFileAssociations\%%E\shell\ExplorerAudioTools\shell\04_ConvertToMp3" /v MUIVerb /t REG_SZ /d "Convert to MP3" /f >nul || goto :fail
    reg add "HKCU\Software\Classes\SystemFileAssociations\%%E\shell\ExplorerAudioTools\shell\04_ConvertToMp3" /v MultiSelectModel /t REG_SZ /d "Player" /f >nul || goto :fail
    reg add "HKCU\Software\Classes\SystemFileAssociations\%%E\shell\ExplorerAudioTools\shell\04_ConvertToMp3\command" /v DelegateExecute /t REG_SZ /d "%EAT_CLSID_CONVERT%" /f >nul || goto :fail
)

echo ExplorerAudioTools installed: MP3 metadata, MP3/WAV GrooveClean, and FLAC/WAV/AIFF MP3 conversion.
echo Windows 11: select audio files ^> Show more options ^> ExplorerAudioTools.
pause
exit /b 0

:fail
echo ERROR: Could not register ExplorerAudioTools. Installation may be incomplete.
pause
exit /b 1
