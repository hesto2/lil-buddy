@echo off
rem Builds lil-buddy and makes dist\lil-buddy-<version>.zip, laid out to extract straight into the game folder.
setlocal
cd /d %~dp0
call build.cmd %1 || exit /b 1
set VER=0.1.0
set STAGE=dist\stage
if exist dist rmdir /s /q dist
mkdir "%STAGE%\Mods" "%STAGE%\UserData\LilBuddy\fog"
copy /y src\Loader\bin\Release\net6.0\LilBuddy.dll "%STAGE%\Mods\" >nul
copy /y src\Core\bin\Release\net6.0\LilBuddy.Core.dll "%STAGE%\UserData\LilBuddy\" >nul
copy /y assets\map\map.jpg "%STAGE%\UserData\LilBuddy\" >nul
copy /y assets\map\map.json "%STAGE%\UserData\LilBuddy\" >nul
copy /y assets\map\fog.json "%STAGE%\UserData\LilBuddy\" >nul
copy /y assets\map\fog\*.png "%STAGE%\UserData\LilBuddy\fog\" >nul
tar -a -c -f "dist\lil-buddy-%VER%.zip" -C "%STAGE%" Mods UserData || exit /b 1
rmdir /s /q "%STAGE%"
echo Made dist\lil-buddy-%VER%.zip
