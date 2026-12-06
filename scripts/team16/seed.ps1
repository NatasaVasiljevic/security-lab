# Tim 16 (ASN-02, ASN-07): upisuje preduslove dodela za demonstraciju u lokalnu bazu jednom komandom.
#
#   powershell -ExecutionPolicy Bypass -File scripts/team16/seed.ps1
#
# Seme i podatke ne pravi ovaj skript nego pravi kod API-ja: skript pokrene API jednom u Developmentu sa
# AssignmentPrerequisites__UseDatabase=true, a API pri pokretanju primeni migraciju preduslova i upiše
# razvojne preduslove (iste kao u memoriji). Zatim skript zaustavi API i proveri podatke u bazi.
#
# 1. Proverava .env i Docker, pokreće servis db ako ne radi i čeka da baza bude spremna.
# 2. Gradi API (osim uz -NoBuild) i proverava da je port slobodan.
# 3. Pokreće API jednom: migracija assignment_prerequisites i razvojni preduslovi.
# 4. Proverava i ispisuje preduslove u bazi.
#
# Ponovno pokretanje je bezbedno: postojeći preduslovi se ne dupliraju i ništa se ne briše.
# Dodele, upisi i ishodi pokušaja ostaju razvojni podaci u memoriji API-ja (nemaju tabele).
# Samo za lokalni razvoj; nikad ga ne usmeravaj na deljenu ili produkcionu bazu.
[CmdletBinding()]
param(
    # Proverava preduslove i ne menja ništa.
    [switch]$CheckOnly,
    [switch]$NoBuild,
    [int]$Port = 5091
)

# Greške se proveravaju izričito (Stop-Seed); 'Stop' bi u Windows PowerShell 5.1 prekinuo skript
# čim spoljni program (docker, dotnet) nešto ispiše na stderr.
$ErrorActionPreference = 'Continue'
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
Set-Location $root

# Razvojni kurs i dodele iz DevelopmentAssignmentData / DevelopmentLockData.
$expectedPrerequisites = 2

function Write-Step([string]$step, [string]$text) {
    Write-Host "$step $text" -ForegroundColor Cyan
}

function Stop-Seed([string]$message) {
    Write-Host "Team 16 seed FAIL: $message" -ForegroundColor Red
    exit 1
}

function Read-EnvFile([string]$path) {
    if (-not (Test-Path -LiteralPath $path)) {
        Stop-Seed "Nema $path. Kopiraj .env.example u .env i postavi POSTGRES_PASSWORD (README, korak 4)."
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
            Stop-Seed "U .env nedostaje $key."
        }
    }
    if ($values['POSTGRES_PASSWORD'] -like 'CHANGE_ME*') {
        Stop-Seed 'Prvo postavi svoju POSTGRES_PASSWORD u .env.'
    }
    return $values
}

# SQL ide kroz stdin: Windows PowerShell 5.1 skida navodnike iz argumenata spoljnih programa.
function Invoke-Psql([hashtable]$envValues, [string]$sql) {
    $output = $sql | & docker compose exec -T db psql -q -v ON_ERROR_STOP=1 -t -A `
        -U $envValues['POSTGRES_USER'] -d $envValues['POSTGRES_DB']
    if ($LASTEXITCODE -ne 0) { Stop-Seed 'psql nije uspeo.' }
    return $output
}

function Test-DatabaseReady([hashtable]$envValues) {
    & docker compose exec -T db pg_isready -q -U $envValues['POSTGRES_USER'] -d $envValues['POSTGRES_DB'] *> $null
    return $LASTEXITCODE -eq 0
}

Write-Step '1/4' 'Provera .env, Docker-a i baze...'
$envValues = Read-EnvFile (Join-Path $root '.env')
if (-not (Get-Command docker -ErrorAction SilentlyContinue)) { Stop-Seed 'Instaliraj i pokreni Docker Desktop.' }
& docker info *> $null
if ($LASTEXITCODE -ne 0) { Stop-Seed 'Docker ne radi. Pokreni Docker Desktop.' }

if (-not (Test-DatabaseReady $envValues)) {
    if ($CheckOnly) { Stop-Seed 'Servis db ne radi (docker compose up -d db). Ništa nije promenjeno.' }
    Write-Host '  Pokrećem servis db (docker compose up -d db)...'
    & docker compose up -d db *> $null
    if ($LASTEXITCODE -ne 0) { Stop-Seed 'docker compose up -d db nije uspeo.' }
}
$ready = $false
for ($attempt = 0; $attempt -lt 60; $attempt++) {
    if (Test-DatabaseReady $envValues) { $ready = $true; break }
    Start-Sleep -Seconds 1
}
if (-not $ready) { Stop-Seed 'Baza nije spremna posle 60 sekundi (docker compose ps, docker compose logs db).' }
Write-Host '  Baza je spremna.' -ForegroundColor Green

Write-Step '2/4' 'Build API-ja i provera porta...'
if (-not $NoBuild -and -not $CheckOnly) {
    & dotnet build backend/Platform.Api/Platform.Api.csproj --configuration Debug --nologo -v q
    if ($LASTEXITCODE -ne 0) { Stop-Seed 'Build nije uspeo. Ništa nije promenjeno.' }
}
$dll = Join-Path $root 'backend/Platform.Api/bin/Debug/net10.0/Platform.Api.dll'
if (-not $CheckOnly -and -not (Test-Path -LiteralPath $dll)) { Stop-Seed "Nema $dll. Pokreni bez -NoBuild." }

# Radi i u Windows PowerShell-u i u pwsh na macOS/Linuxu, bez hvatanja izuzetka.
$listening = [System.Net.NetworkInformation.IPGlobalProperties]::GetIPGlobalProperties().GetActiveTcpListeners()
$portFree = -not ($listening | Where-Object { $_.Port -eq $Port })
if (-not $portFree) { Stop-Seed "Port $Port je zauzet; prosledi drugi sa -Port." }
Write-Host "  Port $Port je slobodan." -ForegroundColor Green

if ($CheckOnly) {
    Write-Host 'Team 16 seed CHECK PASS: .env, Docker, baza i port su spremni. Ništa nije promenjeno (-CheckOnly).' -ForegroundColor Green
    exit 0
}

Write-Step '3/4' 'Pokrećem API jednom: migracija i razvojni preduslovi...'
$builder = [System.Data.Common.DbConnectionStringBuilder]::new()
$builder['Host'] = '127.0.0.1'
$builder['Port'] = '5432'
$builder['Database'] = $envValues['POSTGRES_DB']
$builder['Username'] = $envValues['POSTGRES_USER']
$builder['Password'] = $envValues['POSTGRES_PASSWORD']

$log = Join-Path ([System.IO.Path]::GetTempPath()) ('team16-seed-' + [Guid]::NewGuid().ToString('N') + '.log')
$previous = @{
    ASPNETCORE_ENVIRONMENT = $env:ASPNETCORE_ENVIRONMENT
    AssignmentPrerequisites__UseDatabase = $env:AssignmentPrerequisites__UseDatabase
    ConnectionStrings__Assignments = $env:ConnectionStrings__Assignments
}
$api = $null
$seeded = $false
try {
    # Samo za ovaj proces; lozinka se ne upisuje ni na disk ni u Git.
    $env:ASPNETCORE_ENVIRONMENT = 'Development'
    $env:AssignmentPrerequisites__UseDatabase = 'true'
    $env:ConnectionStrings__Assignments = $builder.ConnectionString

    # Argumenti su jedan string sa putanjama pod navodnicima: tako ih i Windows PowerShell 5.1 i pwsh 7
    # prosleđuju doslovno, pa radi i putanja sa razmacima (niz argumenata Start-Process ne stavlja pod navodnike).
    $contentRoot = Join-Path $root 'backend/Platform.Api'
    $arguments = "`"$dll`" --contentRoot `"$contentRoot`" --urls http://127.0.0.1:$Port"
    $api = Start-Process -FilePath 'dotnet' -PassThru -NoNewWindow `
        -RedirectStandardOutput $log -RedirectStandardError "$log.err" -ArgumentList $arguments

    for ($attempt = 0; $attempt -lt 120; $attempt++) {
        if ($api.HasExited) { break }
        if (Select-String -LiteralPath $log -Pattern 'baza preduslova je spremna' -Quiet -ErrorAction SilentlyContinue) {
            $seeded = $true
            break
        }
        if (Select-String -LiteralPath $log -Pattern 'baza preduslova nije dostupna' -Quiet -ErrorAction SilentlyContinue) {
            break
        }
        Start-Sleep -Seconds 1
    }
    if ($seeded) {
        Select-String -LiteralPath $log -Pattern 'baza preduslova je spremna' |
            Select-Object -First 1 | ForEach-Object { Write-Host "  $($_.Line.Trim())" }
    }
}
finally {
    if ($api -and -not $api.HasExited) { Stop-Process -Id $api.Id -Force -ErrorAction SilentlyContinue }
    foreach ($key in $previous.Keys) { Set-Item -Path "Env:$key" -Value $previous[$key] }
}

if (-not $seeded) {
    Get-Content -LiteralPath $log -ErrorAction SilentlyContinue | Select-Object -Last 30
    Stop-Seed "API nije javio da je baza preduslova spremna. Ceo log: $log"
}
Remove-Item -LiteralPath $log, "$log.err" -ErrorAction SilentlyContinue
Write-Host '  API je zaustavljen.' -ForegroundColor Green

Write-Step '4/4' 'Provera preduslova u bazi...'
$rows = @(Invoke-Psql $envValues @'
SELECT course_id, assignment_id, required_assignment_id, completion_requirement
FROM assignment_prerequisites.prerequisites
ORDER BY course_id, assignment_id;
'@)
Write-Host '  Preduslovi (kurs | dodela | zahteva dodelu | zahtev 1=položeno, 2=položeno ili delimično):'
$rows | ForEach-Object { Write-Host "    $_" }

$migrations = [int](Invoke-Psql $envValues 'SELECT count(*) FROM assignment_prerequisites."__EFMigrationsHistory";')
if ($migrations -lt 1) { Stop-Seed 'Migracija preduslova nije zabeležena.' }
if ($rows.Count -lt $expectedPrerequisites) {
    Stop-Seed "Očekivano bar $expectedPrerequisites razvojna preduslova, pronađeno $($rows.Count)."
}

Write-Host ''
Write-Host 'Team 16 seed PASS: šema i razvojni preduslovi su u bazi.' -ForegroundColor Green
Write-Host 'Pokretanje API-ja sa preduslovima iz baze: postavi AssignmentPrerequisites__UseDatabase=true (README, odeljak Team 16).'
