@echo off
setlocal enabledelayedexpansion

:: ============================================================================
:: PiCode - Build Release para Windows (win-x64)
:: Gera o pacote de distribuição em dist/win-x64/
:: ============================================================================

set "ROOT=%~dp0"
set "ROOT=%ROOT:~0,-1%"
set "DIST_DIR=%ROOT%\dist\win-x64"
set "BACKEND_DIR=%DIST_DIR%\backend"
set "TUI_DIR=%DIST_DIR%\tui"
set "RUNTIME_DIR=%DIST_DIR%\runtime"
set "TUI_SOURCE=%ROOT%\src\Pi.Tui"
set "VERSION=1.0.0"

echo ============================================================================
echo PiCode Release Build - win-x64
echo ============================================================================
echo Root: %ROOT%
echo Dist: %DIST_DIR%
echo Version: %VERSION%
echo ============================================================================

:: ----------------------------------------------------------------------------
:: 1. Limpar builds anteriores
:: ----------------------------------------------------------------------------
echo.
echo [1/6] Limpando builds anteriores...
if exist "%DIST_DIR%" (
    rmdir /s /q "%DIST_DIR%"
    echo     Removido: %DIST_DIR%
)

:: ----------------------------------------------------------------------------
:: 2. Publicar Backend .NET (self-contained, single file)
:: ----------------------------------------------------------------------------
echo.
echo [2/6] Publicando backend .NET (win-x64, self-contained)... 
dotnet publish "%ROOT%\src\PiCode.csproj" ^
    --configuration Release ^
    --runtime win-x64 ^
    --self-contained true ^
    -p:PublishSingleFile=true ^
    -p:IncludeNativeLibrariesForSelfExtract=true ^
    -p:Version=%VERSION% ^
    --output "%BACKEND_DIR%"

if %ERRORLEVEL% neq 0 (
    echo ERRO: dotnet publish falhou com codigo %ERRORLEVEL%
    exit /b %ERRORLEVEL%
)
echo     Backend publicado em: %BACKEND_DIR%

:: ----------------------------------------------------------------------------
:: 3. Compilar TUI (Bun build)
:: ----------------------------------------------------------------------------
echo.
echo [3/6] Compilando TUI (Bun)... 
pushd "%TUI_SOURCE%" >nul
bun install --frozen-lockfile
if %ERRORLEVEL% neq 0 (
    echo ERRO: bun install falhou com codigo %ERRORLEVEL%
    popd >nul
    exit /b %ERRORLEVEL%
)

bun run build
if %ERRORLEVEL% neq 0 (
    echo ERRO: bun run build falhou com codigo %ERRORLEVEL%
    popd >nul
    exit /b %ERRORLEVEL%
)
popd >nul
echo     TUI compilada em: %TUI_SOURCE%\dist

:: ----------------------------------------------------------------------------
:: 4. Copiar arquivos da TUI para dist
:: ----------------------------------------------------------------------------
echo.
echo [4/6] Copiando arquivos da TUI...
mkdir "%TUI_DIR%\dist" 2>nul
xcopy /E /Y /Q "%TUI_SOURCE%\dist\*" "%TUI_DIR%\dist\" >nul
xcopy /E /Y /Q "%TUI_SOURCE%\node_modules" "%TUI_DIR%\node_modules\" >nul
copy /Y "%TUI_SOURCE%\package.json" "%TUI_DIR%\package.json" >nul
copy /Y "%TUI_SOURCE%\bun.lock" "%TUI_DIR%\bun.lock" >nul
echo     TUI copiada para: %TUI_DIR%

:: ----------------------------------------------------------------------------
:: 5. Copiar Bun runtime
:: ----------------------------------------------------------------------------
echo.
echo [5/6] Copiando runtime Bun...
mkdir "%RUNTIME_DIR%" 2>nul
set "BUN_PATH="
where bun >nul 2>&1
if %ERRORLEVEL% equ 0 (
    for %%i in (bun.exe) do set "BUN_PATH=%%~$PATH:i"
) else if exist "%USERPROFILE%\.bun\bin\bun.exe" (
    set "BUN_PATH=%USERPROFILE%\.bun\bin\bun.exe"
) else if exist "%LOCALAPPDATA%\bun\bin\bun.exe" (
    set "BUN_PATH=%LOCALAPPDATA%\bun\bin\bun.exe"
)

if defined BUN_PATH (
    copy /Y "%BUN_PATH%" "%RUNTIME_DIR%\bun.exe" >nul
    echo     Bun copiado para: %RUNTIME_DIR%\bun.exe
) else (
    echo AVISO: bun nao encontrado. O executavel final precisara de Bun instalado no sistema.
)

:: ----------------------------------------------------------------------------
:: 6. Criar launchers
:: ----------------------------------------------------------------------------
echo.
echo [6/6] Criando scripts de inicializacao...

:: PiCode.cmd - Inicia TUI + Backend (modo normal)
(
    echo @echo off
    echo setlocal
    echo set "PI_BACKEND_DLL=%%~dp0backend\PiCode.exe"
    echo set "PI_HOST_LOG=%%~dp0artifacts\debug\pi-host.log"
    echo set "PI_WORKSPACE=%%~dp0"
    echo "%%~dp0runtime\bun.exe" "%%~dp0tui\dist\index.js" %%*
    echo endlocal
) > "%DIST_DIR%\PiCode.cmd"

:: PiCode-Service.cmd - Inicia apenas o backend (--serve)
(
    echo @echo off
    echo setlocal
    echo set "PI_BACKEND_DLL=%%~dp0backend\PiCode.exe"
    echo set "PI_HOST_LOG=%%~dp0artifacts\debug\pi-host.log"
    echo set "PI_WORKSPACE=%%~dp0"
    echo "%%~dp0backend\PiCode.exe" --serve
    echo endlocal
) > "%DIST_DIR%\PiCode-Service.cmd"

:: PiCode-Attach.cmd - Anexa TUI a backend ja rodando
(
    echo @echo off
    echo setlocal
    echo set "PI_BACKEND_DLL=%%~dp0backend\PiCode.exe"
    echo set "PI_HOST_LOG=%%~dp0artifacts\debug\pi-host.log"
    echo set "PI_WORKSPACE=%%~dp0"
    echo "%%~dp0runtime\bun.exe" "%%~dp0tui\dist\index.js" %%*
    echo endlocal
) > "%DIST_DIR%\PiCode-Attach.cmd"

:: Copiar arquivos de documentacao
copy /Y "%ROOT%\README.md" "%DIST_DIR%\README.md" >nul 2>&1
copy /Y "%ROOT%\installer\START_HERE.md" "%DIST_DIR%\START_HERE.md" >nul 2>&1
copy /Y "%ROOT%\installer\THIRD_PARTY_NOTICES.md" "%DIST_DIR%\THIRD_PARTY_NOTICES.md" >nul 2>&1

echo     Launchers criados em: %DIST_DIR%

:: ----------------------------------------------------------------------------
:: Resumo
:: ----------------------------------------------------------------------------
echo.
echo ============================================================================
echo BUILD CONCLUIDO COM SUCESSO
echo ============================================================================
echo.
echo Pacote de distribuicao: %DIST_DIR%
echo.
echo Estrutura:
echo   %DIST_DIR%\
echo   ^|-- backend\          (PiCode.exe self-contained)
echo   ^|-- tui\
echo   ^|   ^|-- dist\         (index.js + assets compilados)
echo   ^|   ^|-- node_modules\ (dependencias Bun)
echo   ^|   ^|-- package.json
echo   ^|   ^|-- bun.lock
echo   ^|-- runtime\
echo   ^|   ^|-- bun.exe       (runtime Bun)
echo   ^|-- PiCode.cmd         (inicia TUI + Backend)
echo   ^|-- PiCode-Service.cmd (inicia apenas backend --serve)
echo   ^|-- PiCode-Attach.cmd  (anexa TUI a backend existente)
echo   ^|-- README.md
echo   ^|-- START_HERE.md
echo   ^|-- THIRD_PARTY_NOTICES.md
echo.
echo Para distribuir: compacte a pasta %DIST_DIR% ou copie-a inteira.
echo O usuario final executa PiCode.cmd
echo ============================================================================

:: Validacao basica: verificar se o executavel principal existe
if exist "%BACKEND_DIR%\PiCode.exe" (
    echo.
    for %%A in ("%BACKEND_DIR%\PiCode.exe") do set "EXE_SIZE=%%~zA"
    echo Validacao: PiCode.exe encontrado (!EXE_SIZE! bytes)
) else (
    echo.
    echo AVISO: PiCode.exe NAO encontrado em %BACKEND_DIR%!
    exit /b 1
)

endlocal