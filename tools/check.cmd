@echo off
rem One command for green or red (A2394): the CI checks locally. See tools\check.py.
cd /d "%~dp0.." || exit /b 1
python tools\check.py %*
exit /b %errorlevel%
