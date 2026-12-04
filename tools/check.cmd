@echo off
rem One command for green or red (A2394): the CI checks locally. See tools\check.py.
rem A2397: python is looked for first (python, else py -3; the Microsoft Store placeholder
rem counts as missing), so a missing Python ends red with a clear line, not a Windows message.
setlocal
cd /d "%~dp0.." || exit /b 1
set "GW_PY="
python -c "import sys" >nul 2>&1 && set "GW_PY=python"
if not defined GW_PY py -3 -c "import sys" >nul 2>&1 && set "GW_PY=py -3"
if not defined GW_PY (
  echo CHECK_RED setup ^(python not found: neither python nor py -3 runs^)
  exit /b 1
)
%GW_PY% tools\check.py %*
exit /b %errorlevel%
