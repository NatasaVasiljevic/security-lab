# AUT-04 (KT2-09): resets the local LabVisibility demo data with one command, without ever losing data.
# 1. Every precondition is checked first: .env, db service, build or existing DLL, free API port, a real
#    login over TCP with the same user, database and password the API uses (the in-container psql uses
#    the local socket and would not check the password), and a dry run of the drop with RESTRICT.
# 2. The current lab_visibility schema is not dropped: it is renamed to lab_visibility_reset_backup.
# 3. The API is started once in Development; the real startup code applies the migration and the seed.
# 4. The new data is checked. Only then is the backup dropped (RESTRICT, never CASCADE). If anything in
#    steps 3-4 fails, the new schema is removed and the backup is renamed back: the old data is restored.
# Local development only; never point it at a shared or production database.
[CmdletBinding()]
param(
    [switch]$NoBuild,
    # Runs every check, including the TCP login and the dry-run drop; changes nothing.
    [switch]$CheckOnly,
    # Test only: fails right after the backup step, to prove that the old data is restored.
    [switch]$SimulateStartupFailureForTest,
    [int]$Port = 5089
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

function Read-EnvFile([string]$path) {
    if (-not (Test-Path -LiteralPath $path)) {
        throw "Missing $path. Copy .env.example to .env and set POSTGRES_PASSWORD (README, local PostgreSQL)."
    }
    $values = @{}
    foreach ($line in Get-Content -LiteralPath $path) {
        $trimmed = $line.Trim()
        if ($trimmed -eq '' -or $trimmed.StartsWith('#') -or -not $trimmed.Contains('=')) { continue }
        $parts = $trimmed.Split('=', 2)
        $values[$parts[0].Trim()] = $parts[1].Trim()
    }
    foreach ($key in 'POSTGRES_USER', 'POSTGRES_DB', 'POSTGRES_PASSWORD') {
        if (-not $values.ContainsKey($key) -or [string]::IsNullOrWhiteSpace($values[$key])) {
            throw "$key is missing in .env."
        }
    }
    if ($values['POSTGRES_PASSWORD'] -like 'CHANGE_ME*') {
        throw 'Set your own POSTGRES_PASSWORD in .env first.'
    }
    return $values
}

# Docker Desktop has "docker compose"; older installs only "docker-compose".
function Invoke-Compose {
    if ($script:composeCommand -eq 'docker-compose') { & docker-compose @args } else { & docker compose @args }
}

function Invoke-Psql([hashtable]$envValues, [string]$sql) {
    $psqlArgs = @('exec', '-T', 'db', 'psql', '-q', '-v', 'ON_ERROR_STOP=1', '-t', '-A',
        '-U', $envValues['POSTGRES_USER'], '-d', $envValues['POSTGRES_DB'])
    # SQL goes through stdin: Windows PowerShell 5.1 strips double quotes from native arguments,
    # which would break the quoted "__EFMigrationsHistory" identifier.
    if ($script:composeCommand -eq 'docker-compose') { $output = $sql | & docker-compose @psqlArgs }
    else { $output = $sql | & docker compose @psqlArgs }
    if ($LASTEXITCODE -ne 0) { throw 'psql failed.' }
    return $output
}

$envValues = Read-EnvFile (Join-Path $root '.env')

$script:composeCommand = 'docker compose'
# Windows PowerShell 5.1 turns native stderr into errors under 'Stop', hence try/catch.
try { & docker compose version *> $null; if ($LASTEXITCODE -ne 0) { $script:composeCommand = 'docker-compose' } }
catch { $script:composeCommand = 'docker-compose' }

$backupSchema = 'lab_visibility_reset_backup'

# The four known tables, then the empty schema; RESTRICT so PostgreSQL refuses (and the transaction
# rolls back) if anything outside the schema depends on them or the schema holds an unknown object.
function Get-DropSql([string]$schema) {
    return "DROP TABLE IF EXISTS $schema.lab_evaluator_key, $schema.lab_public_task, $schema.lab_public_content, $schema.""__EFMigrationsHistory"" RESTRICT; DROP SCHEMA IF EXISTS $schema RESTRICT;"
}

function Test-SchemaExists([string]$schema) {
    return [int](Invoke-Psql $envValues "SELECT count(*) FROM pg_namespace WHERE nspname = '$schema';") -gt 0
}

# Logs in over TCP from a throwaway container on the compose network, with the same user, database and
# password the API gets. Unlike "exec ... psql" (local socket, no password), this fails on a wrong password.
function Test-TcpLogin {
    $loginArgs = @('run', '--rm', '--no-deps', '-T', '-e', "PGPASSWORD=$($envValues['POSTGRES_PASSWORD'])",
        '--entrypoint', 'psql', 'db', '-h', 'db', '-p', '5432',
        '-U', $envValues['POSTGRES_USER'], '-d', $envValues['POSTGRES_DB'],
        '-v', 'ON_ERROR_STOP=1', '-t', '-A', '-c', 'SELECT 1')
    $out = $null
    try { $out = Invoke-Compose @loginArgs } catch { return $false }
    return ($LASTEXITCODE -eq 0 -and (@($out | ForEach-Object { "$_".Trim() }) -contains '1'))
}

Write-Host '1/6 Checking preconditions (nothing is changed in this step)...'
Invoke-Compose up -d db
if ($LASTEXITCODE -ne 0) {
    throw 'docker compose could not start the db service. Is Docker Desktop running? Is port 5432 taken by a local PostgreSQL service? Nothing was changed.'
}
$healthy = $false
for ($attempt = 0; $attempt -lt 60; $attempt++) {
    $id = (Invoke-Compose ps -q db | Select-Object -First 1)
    if ($id) {
        $status = $null
        try { $status = (& docker inspect --format '{{.State.Health.Status}}' $id) } catch { }
        if ($status -eq 'healthy') { $healthy = $true; break }
    }
    Start-Sleep -Seconds 1
}
if (-not $healthy) { throw 'The db service did not become healthy. Nothing was changed.' }

if (-not (Test-TcpLogin)) {
    throw 'Login over TCP with POSTGRES_USER/POSTGRES_PASSWORD from .env failed, so the API could not connect either. The database keeps the password from its first start; fix .env (or reset the volume with docker compose down -v). Nothing was changed.'
}

if (-not $NoBuild) {
    & dotnet build backend/Platform.Api/Platform.Api.csproj --configuration Debug
    if ($LASTEXITCODE -ne 0) { throw 'Build failed. Nothing was changed.' }
}

# The built DLL directly (as in CI), so stopping the process really stops the API.
$dll = Join-Path $root 'backend/Platform.Api/bin/Debug/net10.0/Platform.Api.dll'
if (-not (Test-Path -LiteralPath $dll)) { throw "Missing $dll. Run without -NoBuild. Nothing was changed." }

$listener = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, $Port)
try { $listener.Start() }
catch { throw "Port $Port is in use; pass another -Port. Nothing was changed." }
finally { $listener.Stop() }

if (Test-SchemaExists $backupSchema) {
    throw "Schema $backupSchema already exists from an interrupted run; it may hold the only copy of the data. Check it and drop or rename it by hand. Nothing was changed."
}

try { Invoke-Psql $envValues ("BEGIN; " + (Get-DropSql 'lab_visibility') + " ROLLBACK;") | Out-Null }
catch {
    throw 'Reset refused: something outside lab_visibility depends on its tables, or the schema holds an object this script does not know. Nothing was changed.'
}

if ($CheckOnly) {
    Write-Host 'LabVisibility reset CHECK PASS: all preconditions hold, the TCP login works and the drop would succeed. Nothing was changed (-CheckOnly).'
    return
}

$builder = [System.Data.Common.DbConnectionStringBuilder]::new()
$builder['Host'] = '127.0.0.1'
$builder['Port'] = '5432'
$builder['Database'] = $envValues['POSTGRES_DB']
$builder['Username'] = $envValues['POSTGRES_USER']
$builder['Password'] = $envValues['POSTGRES_PASSWORD']

Write-Host "2/6 Keeping the current data aside (lab_visibility -> $backupSchema)..."
$hadData = Test-SchemaExists 'lab_visibility'
if ($hadData) { Invoke-Psql $envValues "ALTER SCHEMA lab_visibility RENAME TO $backupSchema;" | Out-Null }

$log = Join-Path ([System.IO.Path]::GetTempPath()) ("labvisibility-reset-" + [Guid]::NewGuid().ToString('N') + '.log')
$previousEnvironment = $env:ASPNETCORE_ENVIRONMENT
$previousConnection = $env:ConnectionStrings__LabVisibility
$api = $null
try {
    if ($SimulateStartupFailureForTest) { throw 'Simulated startup failure (-SimulateStartupFailureForTest).' }

    Write-Host '3/6 Starting the API once: migration + demo seed...'
    try {
        # Only for the child process; never written to disk or to Git.
        $env:ASPNETCORE_ENVIRONMENT = 'Development'
        $env:ConnectionStrings__LabVisibility = $builder.ConnectionString

        $api = Start-Process -FilePath 'dotnet' -PassThru -NoNewWindow `
            -RedirectStandardOutput $log -RedirectStandardError "$log.err" `
            -ArgumentList @($dll, '--contentRoot', (Join-Path $root 'backend/Platform.Api'), '--urls', "http://127.0.0.1:$Port")

        $ready = $false
        for ($attempt = 0; $attempt -lt 90; $attempt++) {
            if ($api.HasExited) { break }
            try {
                $response = Invoke-WebRequest -UseBasicParsing -Uri "http://127.0.0.1:$Port/api/health" -TimeoutSec 2
                if ($response.StatusCode -eq 200) { $ready = $true; break }
            }
            catch { }
            Start-Sleep -Seconds 1
        }
        if (-not $ready) {
            Get-Content -LiteralPath $log -ErrorAction SilentlyContinue | Select-Object -Last 30
            throw 'The API did not start.'
        }
    }
    finally {
        if ($api -and -not $api.HasExited) { Stop-Process -Id $api.Id -Force -ErrorAction SilentlyContinue }
        $env:ASPNETCORE_ENVIRONMENT = $previousEnvironment
        $env:ConnectionStrings__LabVisibility = $previousConnection
    }

    Write-Host '4/6 Checking the new data...'
    $labs = [int](Invoke-Psql $envValues 'SELECT count(*) FROM lab_visibility.lab_public_content;')
    $tasks = [int](Invoke-Psql $envValues 'SELECT count(*) FROM lab_visibility.lab_public_task;')
    $keys = [int](Invoke-Psql $envValues 'SELECT count(*) FROM lab_visibility.lab_evaluator_key;')
    $answerTables = @(Invoke-Psql $envValues "SELECT table_name FROM information_schema.columns WHERE table_schema = 'lab_visibility' AND column_name ILIKE '%answer%';")

    if ($labs -ne 2 -or $tasks -ne 3 -or $keys -ne 3) {
        throw "Unexpected seed: $labs labs, $tasks tasks, $keys key rows (expected 2, 3, 3)."
    }
    if ($answerTables.Count -ne 1 -or $answerTables[0] -ne 'lab_evaluator_key') {
        throw 'An answer column exists outside lab_evaluator_key.'
    }
}
catch {
    $reason = $_.Exception.Message
    Write-Host 'Reset failed; restoring the previous data...'
    $restore = "BEGIN; " + (Get-DropSql 'lab_visibility')
    if ($hadData) { $restore += " ALTER SCHEMA $backupSchema RENAME TO lab_visibility;" }
    $restore += " COMMIT;"
    try { Invoke-Psql $envValues $restore | Out-Null }
    catch {
        throw "Reset failed ($reason) and the automatic restore also failed. The previous data is still in schema $backupSchema; rename it back to lab_visibility by hand."
    }
    throw "Reset failed: $reason The previous lab_visibility data was restored; nothing was lost."
}

Write-Host "5/6 New data verified; dropping the backup ($backupSchema, RESTRICT)..."
if ($hadData) { Invoke-Psql $envValues ("BEGIN; " + (Get-DropSql $backupSchema) + " COMMIT;") | Out-Null }

Remove-Item -LiteralPath $log, "$log.err" -ErrorAction SilentlyContinue
Write-Host "6/6 LabVisibility reset PASS: $labs labs (4444... published, 5555... draft), $tasks tasks, $keys key rows; answers only in lab_evaluator_key."
