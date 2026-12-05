#requires -Version 5.1
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'

$repositoryRoot = Join-Path $PSScriptRoot '../..'
$psqlCommand = 'psql -v ON_ERROR_STOP=1 -X -U "$POSTGRES_USER" -d "$POSTGRES_DB"'
$sqlFiles = @(
    'scripts/audit/seed-dev-events.sql'
    'scripts/audit/demo-audit-summary.sql'
)

Push-Location $repositoryRoot
try {
    if (-not (Test-Path -LiteralPath '.env')) {
        throw 'Copy .env.example to .env and set the local passwords first (see docs/DEVELOPMENT.md).'
    }

    $runningServices = @(docker compose --env-file .env ps --status running --services)
    if ($LASTEXITCODE -ne 0) {
        throw 'Docker Compose failed. Start Docker Desktop and check the values in .env.'
    }
    if ($runningServices -notcontains 'db') {
        throw 'The local database is not running. Start it with: docker compose up -d db'
    }

    foreach ($sqlFile in $sqlFiles) {
        Write-Host "Running $sqlFile"
        Get-Content -Raw -LiteralPath $sqlFile | docker compose --env-file .env exec -T db sh -c $psqlCommand
        if ($LASTEXITCODE -ne 0) {
            throw "$sqlFile failed. Check that the Audit migration was applied (see docs/DEVELOPMENT.md)."
        }
    }
}
finally {
    Pop-Location
}
