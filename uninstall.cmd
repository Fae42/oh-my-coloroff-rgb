@echo off
if not exist "%~dp0bin\RgbAuto.exe" goto missing
"%~dp0bin\RgbAuto.exe" --uninstall
if not "%ERRORLEVEL%"=="0" goto fail
exit /b 0

:missing
echo RGB Auto Off uninstall failed: bin\RgbAuto.exe not found.
:fail
echo.
echo RGB Auto Off uninstall failed. See the error above.
pause
exit /b 1
