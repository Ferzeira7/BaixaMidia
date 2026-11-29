@echo off
cd /d "%~dp0"
if not exist "dist\BaixaMidia.exe" (
  echo O executavel ainda nao foi gerado. Execute GERAR_EXE.bat primeiro.
  pause
  exit /b 1
)
start "" "dist\BaixaMidia.exe"
