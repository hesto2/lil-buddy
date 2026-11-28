@echo off
rem Builds both parts of lil-buddy. Pass your game folder if it isn't the Steam default, e.g.
rem   build.cmd "D:\SteamLibrary\steamapps\common\Slime Rancher 2"
setlocal
set GAMEDIR=%~1
if not defined GAMEDIR set "GAMEDIR=C:\Program Files (x86)\Steam\steamapps\common\Slime Rancher 2"
cd /d %~dp0
dotnet build src\Loader\LilBuddy.Loader.csproj -c Release "-p:GameDir=%GAMEDIR%" || exit /b 1
dotnet build src\Core\LilBuddy.Core.csproj -c Release "-p:GameDir=%GAMEDIR%" || exit /b 1
echo.
echo Built:
echo   src\Loader\bin\Release\net6.0\LilBuddy.Loader.dll -^> "%GAMEDIR%\Mods\"
echo   src\Core\bin\Release\net6.0\DroneCam.Core.dll     -^> "%GAMEDIR%\UserData\DroneCam\"
