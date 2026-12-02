[CmdletBinding(DefaultParameterSetName = 'Version')]
param(
    [Parameter(Mandatory = $true, ParameterSetName = 'Version')]
    [string]$Version,

    [Parameter(Mandatory = $true, ParameterSetName = 'Bump')]
    [ValidateSet('patch', 'minor', 'major')]
    [string]$Bump,

    [string]$Root,

    [switch]$SkipTests,

    [switch]$SkipBuild
)

$ErrorActionPreference = 'Stop'

if (-not $Root) {
    $scriptPath = $MyInvocation.MyCommand.Path
    if (-not $scriptPath) {
        $scriptPath = Join-Path $PSScriptRoot 'release.ps1'
    }
    $Root = (Resolve-Path (Join-Path (Split-Path -Parent $scriptPath) '..')).Path
}

function Invoke-Git {
    param(
        [Parameter(Mandatory = $true)]
        [string[]]$GitArgs
    )

    # Native stderr (progresso de fetch/push) nao deve virar erro com EAP=Stop.
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $output = & git @GitArgs 2>&1
        $exitCode = $LASTEXITCODE
    } finally {
        $ErrorActionPreference = $previous
    }

    if ($exitCode -ne 0) {
        throw "git $($GitArgs -join ' ') falhou (codigo $exitCode):`n$($output | Out-String)"
    }

    return $output
}

function Get-LatestStableVersion {
    $versions = @()
    foreach ($tag in @(Invoke-Git @('-C', $Root, 'tag', '--list', 'v*'))) {
        $candidate = "$tag".Trim()
        if ($candidate -match '^v(\d+\.\d+\.\d+)$') {
            $versions += [version]$Matches[1]
        }
    }

    if ($versions.Count -eq 0) {
        return [version]'0.0.0'
    }

    return $versions | Sort-Object -Descending | Select-Object -First 1
}

if ($Version) {
    if ($Version -notmatch '^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$') {
        throw "Versao invalida: $Version. Use o formato X.Y.Z ou X.Y.Z-sufixo."
    }
} else {
    $latest = Get-LatestStableVersion
    switch ($Bump) {
        'major' { $Version = "$($latest.Major + 1).0.0" }
        'minor' { $Version = "$($latest.Major).$($latest.Minor + 1).0" }
        'patch' { $Version = "$($latest.Major).$($latest.Minor).$($latest.Build + 1)" }
    }
}

$tagName = "v$Version"
$packageScript = Join-Path $PSScriptRoot 'package-release.ps1'

Push-Location $Root
Write-Host "Preparando release $tagName..."
try {
    $branch = ("$(Invoke-Git @('rev-parse', '--abbrev-ref', 'HEAD') | Select-Object -First 1)").Trim()
    if ($branch -ne 'main' -and $branch -ne 'master') {
        throw "O release deve ser feito a partir da main ou master. Branch atual: $branch."
    }

    $changes = @(Invoke-Git @('status', '--porcelain'))
    if ($changes.Count -gt 0) {
        throw "Working tree nao esta limpo. Commit ou descarte as alteracoes antes do release."
    }

    Write-Host "Buscando tags do origin..."
    Invoke-Git @('fetch', 'origin', '--tags', '--prune') | Out-Null

    $localTags = @(Invoke-Git @('tag', '--list', $tagName))
    if ($localTags.Count -gt 0) {
        throw "A tag $tagName ja existe localmente."
    }

    $remoteTags = @(Invoke-Git @('ls-remote', '--tags', 'origin', "refs/tags/$tagName"))
    if ($remoteTags.Count -gt 0) {
        throw "A tag $tagName ja existe no origin."
    }

    $head = ("$(Invoke-Git @('rev-parse', 'HEAD') | Select-Object -First 1)").Trim()
    $remoteHead = ("$(Invoke-Git @('rev-parse', "origin/$branch") | Select-Object -First 1)").Trim()
    if ($head -ne $remoteHead) {
        throw "A branch $branch local nao esta sincronizada com origin/$branch. Faca pull/push antes do release."
    }

    if (-not $SkipTests) {
        Write-Host "Executando testes .NET..."
        & dotnet test (Join-Path $Root 'Pi.sln') --configuration Release
        if ($LASTEXITCODE -ne 0) {
            throw "dotnet test falhou com codigo $LASTEXITCODE."
        }

        Write-Host "Executando verificacoes da TUI..."
        Push-Location (Join-Path $Root 'src\Pi.Tui')
        try {
            & bun install --frozen-lockfile
            if ($LASTEXITCODE -ne 0) {
                throw "bun install falhou com codigo $LASTEXITCODE."
            }

            & bun run check:arch
            if ($LASTEXITCODE -ne 0) {
                throw "bun run check:arch falhou com codigo $LASTEXITCODE."
            }

            & bun run typecheck
            if ($LASTEXITCODE -ne 0) {
                throw "bun run typecheck falhou com codigo $LASTEXITCODE."
            }

            & bun test
            if ($LASTEXITCODE -ne 0) {
                throw "bun test falhou com codigo $LASTEXITCODE."
            }
        } finally {
            Pop-Location
        }
    }

    if (-not $SkipBuild) {
        Write-Host "Gerando pacote portatil $Version..."
        & $packageScript -Version $Version -SkipInstaller -Zip
        if ($LASTEXITCODE -ne 0) {
            throw "package-release.ps1 falhou com codigo $LASTEXITCODE."
        }
    }

    Write-Host "Criando tag $tagName..."
    Invoke-Git @('tag', '-a', $tagName, '-m', "Release $tagName") | Out-Null

    try {
        Write-Host "Enviando branch $branch..."
        Invoke-Git @('push', 'origin', $branch) | Out-Null

        Write-Host "Enviando tag $tagName..."
        Invoke-Git @('push', 'origin', $tagName) | Out-Null
    } catch {
        Write-Warning "A tag local $tagName foi criada, mas o push falhou. Corrija o problema e envie com: git push origin $tagName"
        throw
    }

    Write-Host ""
    Write-Host "Release $tagName enviado. O GitHub Actions vai validar, empacotar e publicar o release."
    if (-not $SkipBuild) {
        Write-Host "Pacote local: $(Join-Path $Root "artifacts\release\Pi-Harness-$Version-win-x64.zip")"
    }
} finally {
    Pop-Location
}
