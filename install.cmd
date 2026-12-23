@echo off
if not exist "%~dp0bin\RgbAuto.exe" goto missing
"%~dp0bin\RgbAuto.exe" --install
if not "%ERRORLEVEL%"=="0" goto fail
start "" /D "%~dp0bin" "%~dp0bin\RgbAuto.exe"
if not "%ERRORLEVEL%"=="0" goto fail
exit /b 0

:missing
echo RGB Auto Off installation failed: bin\RgbAuto.exe not found.
:fail
echo.
echo RGB Auto Off installation failed. See the error above.
pause
exit /b 1
