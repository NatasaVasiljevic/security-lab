[CmdletBinding()]
param([switch]$CleanUp, [switch]$VerifyRepeat, [switch]$NoBuild)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$runId = [Guid]::NewGuid().ToString('N')
$container = "securitylab-team20-demo-$runId"
$database = "team20_demo_$runId"
$results = Join-Path $root "TestResults/team20-demo-$runId"
$savedPassword = $env:POSTGRES_PASSWORD
$savedConnection = $env:TEAM20_DEMO_POSTGRES
$started = $false
$seeded = $false
New-Item -ItemType Directory -Path $results -Force | Out-Null
Push-Location $root
try {
    $env:POSTGRES_PASSWORD = [Guid]::NewGuid().ToString('N') + [Guid]::NewGuid().ToString('N')
    docker run --detach --rm --name $container --label 'securitylab.owner=team20-demo' `
        --publish '127.0.0.1::5432' --env POSTGRES_USER=team20_demo --env "POSTGRES_DB=$database" --env POSTGRES_PASSWORD `
        --health-cmd "pg_isready -U team20_demo -d $database" --health-interval 1s --health-timeout 3s --health-retries 30 postgres:17-alpine | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Nije pokrenut namenski demo kontejner.' }
    $started = $true
    $deadline = [DateTime]::UtcNow.AddSeconds(45)
    do {
        $health = docker inspect --format '{{.State.Health.Status}}' $container
        if ($health -eq 'healthy') { break }
        if ([DateTime]::UtcNow -ge $deadline) { throw 'Demo baza nije spremna.' }
        Start-Sleep -Seconds 1
    } while ($true)
    $binding = docker port $container 5432/tcp
    if ($binding -notmatch '^127\.0\.0\.1:(\d+)$') { throw 'Očekivan je samo loopback port.' }
    $connection = [System.Data.Common.DbConnectionStringBuilder]::new()
    $connection['Host'] = '127.0.0.1'
    $connection['Port'] = $Matches[1]
    $connection['Database'] = $database
    $connection['Username'] = 'team20_demo'
    $connection['Password'] = $env:POSTGRES_PASSWORD
    $env:TEAM20_DEMO_POSTGRES = $connection.ConnectionString
    $arguments = @('run', '--project', 'tools/Team20.DemoSeed/Team20.DemoSeed.csproj', '--configuration', 'Release')
    if ($NoBuild) { $arguments += '--no-build' }
    $arguments += @('--', (Join-Path $results 'manifest.json'))
    & dotnet @arguments
    if ($LASTEXITCODE -ne 0) { throw 'Demo seed nije uspeo.' }
    if ($VerifyRepeat) {
        & dotnet @arguments
        if ($LASTEXITCODE -ne 0) { throw 'Ponovljeni seed nije uspeo.' }
    }
    $seeded = $true
    Write-Output "Manifest bez tajni: $results/manifest.json"
    if (-not $CleanUp) {
        Write-Output "Namenski demo kontejner: $container"
        Write-Output "Pregled: docker exec $container psql -U team20_demo -d $database -c 'TABLE authoring.laboratories'"
        Write-Output "Uklanjanje samo ovog demo kontejnera: docker rm -f -v $container"
    }
}
finally {
    if ($started -and ($CleanUp -or -not $seeded)) { docker rm --force --volumes $container | Out-Null }
    $env:POSTGRES_PASSWORD = $savedPassword
    $env:TEAM20_DEMO_POSTGRES = $savedConnection
    Pop-Location
}
