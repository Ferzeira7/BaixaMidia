@echo off
setlocal
cd /d "%~dp0"
set DOTNET_CLI_TELEMETRY_OPTOUT=1
set DOTNET_NOLOGO=1

rem Usa o SDK local (.dotnet) se existir; senao, o dotnet instalado no sistema.
set "DOTNET=%~dp0.dotnet\dotnet.exe"
if not exist "%DOTNET%" set "DOTNET=dotnet"

"%DOTNET%" --version >nul 2>nul
if errorlevel 1 (
  echo O SDK do .NET 10 nao foi encontrado.
  echo Instale em https://dotnet.microsoft.com/download/dotnet/10.0
  echo ou rode: powershell -ExecutionPolicy Bypass -c "iwr https://dot.net/v1/dotnet-install.ps1 -OutFile $env:TEMP\di.ps1; & $env:TEMP\di.ps1 -Channel 10.0 -InstallDir .dotnet -NoPath"
  echo O .exe publicado nao precisa de Python nem do .NET no computador de destino.
  pause
  exit /b 1
)

"%DOTNET%" publish BaixaMidia.Windows\BaixaMidia.Windows.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeAllContentForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:PublishTrimmed=false -p:NuGetAudit=false -o dist
if errorlevel 1 goto erro
if exist dist\BaixaMidia.pdb del /q dist\BaixaMidia.pdb

echo.
echo Executavel criado em: dist\BaixaMidia.exe
pause
exit /b 0

:erro
echo.
echo A compilacao falhou. Confira a instalacao do .NET 10 e a conexao com a internet.
pause
exit /b 1
