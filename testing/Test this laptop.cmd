@echo off
rem Reads this laptop for about 20 seconds and saves what worked in "results". Changes nothing.
echo Fettle is checking this laptop. This takes about 20 seconds.
start "" /wait "%~dp0app\Fettle.exe" --check "%~dp0results"
if errorlevel 1 (echo Something went wrong. The newest file in "results" says what.) else (echo Done. The result is in the "results" folder.)
pause
