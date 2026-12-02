param(
    [Parameter(Mandatory = $true)]
    [string]$Version,

    [string]$Root,

    [string]$OutputDir,

    [switch]$SkipInstaller,

    [switch]$Zip
)

$ErrorActionPreference = "Stop"

if (-not $Root) {
    $scriptPath = $MyInvocation.MyCommand.Path
    if (-not $scriptPath) {
        $scriptPath = Join-Path $PSScriptRoot "package-release.ps1"
    }
    $Root = (Resolve-Path (Join-Path (Split-Path -Parent $scriptPath) "..")).Path
}

if ($Version -notmatch '^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$') {
    throw "Versão inválida: $Version"
}

if (-not $OutputDir) {
    $OutputDir = Join-Path $Root "artifacts\release"
}

$expectedRoot = Join-Path $Root "artifacts\release"
$fullOutput = [IO.Path]::GetFullPath($OutputDir)
$fullExpected = [IO.Path]::GetFullPath($expectedRoot)
if (
    $fullOutput -ne $fullExpected -and
    -not $fullOutput.StartsWith(
        $fullExpected + [IO.Path]::DirectorySeparatorChar,
        [StringComparison]::OrdinalIgnoreCase
    )
) {
    throw "OutputDir deve ficar dentro de $fullExpected. Recebido: $fullOutput"
}

$payload = Join-Path $fullOutput "payload"
if (Test-Path -LiteralPath $payload) {
    Remove-Item -LiteralPath $payload -Recurse -Force
}

$backendDir = Join-Path $payload "backend"
$runtimeDir = Join-Path $payload "runtime"
$tuiDir = Join-Path $payload "tui"
New-Item -ItemType Directory -Path $backendDir, $runtimeDir, $tuiDir -Force | Out-Null
New-Item -ItemType Directory -Path (Join-Path $tuiDir "dist") -Force | Out-Null

Write-Host "Publicando backend win-x64 self-contained..."
dotnet publish (Join-Path $Root "src\Pi.Harness.csproj") `
    --configuration Release `
    --runtime win-x64 `
    --self-contained true `
    -p:Version=$Version `
    --output $backendDir
if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish falhou com código $LASTEXITCODE"
}

$tuiSource = Join-Path $Root "src\Pi.Tui"
Write-Host "Compilando TUI..."
Push-Location $tuiSource
try {
    bun install --frozen-lockfile
    if ($LASTEXITCODE -ne 0) {
        throw "bun install falhou com código $LASTEXITCODE"
    }

    bun run build
    if ($LASTEXITCODE -ne 0) {
        throw "bun run build falhou com código $LASTEXITCODE"
    }
} finally {
    Pop-Location
}

Copy-Item -Path (Join-Path $tuiSource "dist\*") -Destination (Join-Path $tuiDir "dist") -Recurse -Force
Copy-Item -Path (Join-Path $tuiSource "node_modules") -Destination (Join-Path $tuiDir "node_modules") -Recurse -Force
Copy-Item -Path (Join-Path $tuiSource "package.json") -Destination (Join-Path $tuiDir "package.json") -Force
Copy-Item -Path (Join-Path $tuiSource "bun.lock") -Destination (Join-Path $tuiDir "bun.lock") -Force

$bunCommand = Get-Command bun -CommandType Application -ErrorAction Stop
if (-not $bunCommand.Source) {
    throw "Não foi possível localizar o executável do Bun."
}
Copy-Item -LiteralPath $bunCommand.Source -Destination (Join-Path $runtimeDir "bun.exe") -Force

Copy-Item -Path (Join-Path $Root "README.md") -Destination (Join-Path $payload "README.md") -Force
Copy-Item -Path (Join-Path $Root ".env.example") -Destination (Join-Path $payload ".env.example") -Force
Copy-Item -Path (Join-Path $Root "installer\START_HERE.md") -Destination (Join-Path $payload "START_HERE.md") -Force
Copy-Item -Path (Join-Path $Root "installer\THIRD_PARTY_NOTICES.md") -Destination (Join-Path $payload "THIRD_PARTY_NOTICES.md") -Force

$launcher = @'
@echo off
setlocal
set "PI_BACKEND_DLL=%~dp0backend\Pi.Harness.exe"
set "PI_HOST_LOG=%~dp0artifacts\debug\pi-host.log"
set "PI_WORKSPACE=%~dp0"
"%~dp0runtime\bun.exe" "%~dp0tui\dist\index.js" %*
endlocal
'@
Set-Content -LiteralPath (Join-Path $payload "Pi-Harness.cmd") -Value $launcher -Encoding ascii

$launcherService = @'
@echo off
setlocal
set "PI_BACKEND_DLL=%~dp0backend\Pi.Harness.exe"
set "PI_HOST_LOG=%~dp0artifacts\debug\pi-host.log"
set "PI_WORKSPACE=%~dp0"
"%~dp0backend\Pi.Harness.exe" --serve
endlocal
'@
Set-Content -LiteralPath (Join-Path $payload "Pi-Harness-Service.cmd") -Value $launcherService -Encoding ascii

$launcherAttach = @'
@echo off
setlocal
set "PI_BACKEND_DLL=%~dp0backend\Pi.Harness.exe"
set "PI_HOST_LOG=%~dp0artifacts\debug\pi-host.log"
set "PI_WORKSPACE=%~dp0"
"%~dp0runtime\bun.exe" "%~dp0tui\dist\index.js" %*
endlocal
'@
Set-Content -LiteralPath (Join-Path $payload "Pi-Harness-Attach.cmd") -Value $launcherAttach -Encoding ascii

if (-not $SkipInstaller) {
    $iscc = Join-Path ${env:ProgramFiles(x86)} "Inno Setup 6\ISCC.exe"
    if (-not (Test-Path -LiteralPath $iscc)) {
        $found = Get-Command ISCC.exe -CommandType Application -ErrorAction SilentlyContinue
        if ($found) {
            $iscc = $found.Source
        } else {
            throw "ISCC.exe não encontrado. Instale o Inno Setup 6 ou use -SkipInstaller."
        }
    }

    Copy-Item -Path (Join-Path $Root "installer\PiHarness.iss") -Destination (Join-Path $fullOutput "PiHarness.iss") -Force

    $previous = Get-Location
    try {
        Set-Location $fullOutput
        & $iscc "/DAppVersion=$Version" "PiHarness.iss"
        if ($LASTEXITCODE -ne 0) {
            throw "ISCC falhou com código $LASTEXITCODE"
        }
    } finally {
        Set-Location $previous
    }

    $installerName = "Pi-Harness-setup-$Version-win-x64.exe"
    $installerPath = Join-Path (Join-Path $fullOutput "installer") $installerName
    $installer = Get-Item -LiteralPath $installerPath -ErrorAction SilentlyContinue
    if (-not $installer) {
        throw "Instalador não encontrado: $installerPath"
    }

    Write-Host "Instalador: $($installer.FullName)"
}

if ($Zip) {
    $zipName = "Pi-Harness-$Version-win-x64.zip"
    $zipPath = Join-Path $fullOutput $zipName

    if (Test-Path -LiteralPath $zipPath) {
        Remove-Item -LiteralPath $zipPath -Force
    }

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::CreateFromDirectory(
        $payload,
        $zipPath,
        [IO.Compression.CompressionLevel]::Optimal,
        $false)

    $zipFile = Get-Item -LiteralPath $zipPath
    Write-Host "Pacote portátil: $($zipFile.FullName) ($($zipFile.Length) bytes)"
}

Write-Host "Pacote pronto em: $payload"
