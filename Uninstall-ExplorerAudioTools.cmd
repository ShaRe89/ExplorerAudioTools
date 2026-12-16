@echo off
setlocal
rem Removes only ExplorerAudioTools registry entries, not application files.
reg delete "HKCU\Software\Classes\SystemFileAssociations\.mp3\shell\ExplorerAudioTools" /f >nul 2>nul
reg delete "HKCU\Software\Classes\CLSID\{C78FFB2A-2CEB-475C-92D9-F86A59C10674}" /f >nul 2>nul
reg delete "HKCU\Software\Classes\SystemFileAssociations\.wav\shell\ExplorerAudioTools" /f >nul 2>nul
reg delete "HKCU\Software\Classes\CLSID\{B8A64E28-7451-47C8-86DA-8E94E761D0C1}" /f >nul 2>nul
reg delete "HKCU\Software\Classes\CLSID\{3EC8C82A-B333-464E-9C6F-FE464102E91D}" /f >nul 2>nul
for %%E in (.flac .aif .aiff) do reg delete "HKCU\Software\Classes\SystemFileAssociations\%%E\shell\ExplorerAudioTools" /f >nul 2>nul
reg delete "HKCU\Software\Classes\CLSID\{04EBE557-A07A-4563-BE09-D041EA36A030}" /f >nul 2>nul
echo ExplorerAudioTools context menu unregistered for this user.
pause
