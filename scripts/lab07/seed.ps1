# Tim 14 (LAB-07): demo podaci za prikaz laboratorije na srpskom i engleskom, jednom komandom.
#
#   powershell -ExecutionPolicy Bypass -File scripts/lab07/seed.ps1
#
# 1. Proverava .env i Docker i ceka da baza (servis db) bude spremna.
# 2. Primenjuje migracije koje LAB-07 koristi: REV revizije (sema laboratories), REV dozvole
#    (sema revision_security), prevode (sema lab_localization) i vidljivost Tima 6 (sema lab_visibility).
#    Postojece migracije se preskacu.
# 3. Izvrsava scripts/lab07/seed.sql preko psql-a u kontejneru baze: objavljena revizija demo
#    laboratorije 77777777-..., njen engleski prevod, jedan nacrt bez prevoda i REV dozvole.
# 4. Proverava podatke u bazi i ispisuje ih.
#
# Ponovno pokretanje je bezbedno: postojeci zapisi se ne menjaju i nista se ne brise.
# Connection string se pravi iz .env samo za ovo pokretanje i ne upisuje se na disk.
# Samo za lokalni razvoj; nikad je ne usmeravaj na deljenu ili produkcionu bazu.
# Fajl je namerno samo ASCII, da ga Windows PowerShell 5.1 ispravno procita i bez BOM-a.
[CmdletBinding()]
param(
    # Proverava preduslove i ne menja nista.
    [switch]$CheckOnly,
    # Preskace dotnet ef (migracije su vec primenjene).
    [switch]$SkipMigrations
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$lab = '77777777-7777-7777-7777-777777777777'
$publishedRevision = '07070707-0000-4000-8000-000000000001'
$draftRevision = '07070707-0000-4000-8000-000000000002'

function Write-Step([string]$Number, [string]$Text) {
    Write-Host ''
    Write-Host "$Number $Text" -ForegroundColor Cyan
}

function Read-EnvFile([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path)) {
        throw "Nema fajla .env u $root. Kopiraj .env.example u .env i postavi POSTGRES_PASSWORD i Seed__DevelopmentPassword."
    }
    $values = @{}
    foreach ($line in Get-Content -LiteralPath $Path) {
        $trimmed = $line.Trim()
        if ($trimmed -eq '' -or $trimmed.StartsWith('#') -or -not $trimmed.Contains('=')) { continue }
        $parts = $trimmed.Split([char[]]@('='), 2)
        $values[$parts[0].Trim()] = $parts[1].Trim().Trim('"', "'")
    }
    foreach ($key in 'POSTGRES_USER', 'POSTGRES_DB', 'POSTGRES_PASSWORD') {
        if (-not $values.ContainsKey($key) -or [string]::IsNullOrWhiteSpace($values[$key])) {
            throw "U .env nedostaje $key (vidi .env.example)."
        }
        if ($values[$key] -like 'CHANGE_ME*') { throw "U .env postavi svoju vrednost za $key (sada je CHANGE_ME...)." }
    }
    return $values
}

function Invoke-Compose {
    & docker compose @args
}

function Wait-Database([int]$TimeoutSeconds = 60) {
    Invoke-Compose up -d db
    if ($LASTEXITCODE -ne 0) {
        throw 'docker compose ne moze da pokrene servis db. Da li radi Docker Desktop? Da li je port 5432 zauzet?'
    }
    for ($attempt = 0; $attempt -lt $TimeoutSeconds; $attempt++) {
        $id = (Invoke-Compose ps -q db | Select-Object -First 1)
        if ($id) {
            $status = $null
            try { $status = (& docker inspect --format '{{.State.Health.Status}}' $id) } catch { }
            if ($status -eq 'healthy') { return $id }
        }
        Start-Sleep -Seconds 1
    }
    throw 'Servis db nije postao healthy.'
}

# SQL ide kroz stdin: Windows PowerShell 5.1 skida navodnike iz argumenata, a imena tabela ih imaju.
function Invoke-Psql([hashtable]$EnvValues, [string]$Sql) {
    $output = $Sql | & docker compose exec -T db psql -q -v ON_ERROR_STOP=1 -t -A -F '|' `
        -U $EnvValues['POSTGRES_USER'] -d $EnvValues['POSTGRES_DB']
    if ($LASTEXITCODE -ne 0) { throw 'psql nije uspeo.' }
    return @($output | Where-Object { "$_".Trim() -ne '' } | ForEach-Object { "$_".Trim() })
}

# Fajl se kopira u kontejner, pa psql cita tacne UTF-8 bajtove (sa kvacicama), i na Windows PowerShell 5.1.
function Invoke-PsqlFile([hashtable]$EnvValues, [string]$ContainerId, [string]$Path) {
    $target = '/tmp/lab07-seed.sql'
    & docker cp $Path "$($ContainerId):$target"
    if ($LASTEXITCODE -ne 0) { throw 'docker cp nije uspeo.' }
    try {
        Invoke-Compose exec -T db psql -q -v ON_ERROR_STOP=1 -U $EnvValues['POSTGRES_USER'] -d $EnvValues['POSTGRES_DB'] -f $target
        if ($LASTEXITCODE -ne 0) { throw 'seed.sql nije uspeo (poruka iznad).' }
    }
    finally {
        Invoke-Compose exec -T db rm -f $target *> $null
    }
}

function Invoke-Ef([string[]]$Arguments) {
    & dotnet ef database update @Arguments
    if ($LASTEXITCODE -ne 0) { throw "dotnet ef database update nije uspeo: $($Arguments -join ' ')" }
}

Push-Location $root
$savedVariables = @{}
try {
    Write-Step '1/4' 'Provera .env, Docker-a i baze...'
    $envValues = Read-EnvFile (Join-Path $root '.env')
    if (-not (Get-Command docker -ErrorAction SilentlyContinue)) { throw 'Nema docker komande: instaliraj i pokreni Docker Desktop.' }
    $containerId = Wait-Database
    Write-Host '  Baza je spremna.' -ForegroundColor Green

    $builder = New-Object System.Data.Common.DbConnectionStringBuilder
    $builder['Host'] = '127.0.0.1'
    $builder['Port'] = '5432'
    $builder['Database'] = $envValues['POSTGRES_DB']
    $builder['Username'] = $envValues['POSTGRES_USER']
    $builder['Password'] = $envValues['POSTGRES_PASSWORD']
    $connection = $builder.ConnectionString

    if ($CheckOnly) {
        Write-Host 'LAB-07 seed CHECK PASS: .env i baza su spremni; nista nije promenjeno (-CheckOnly).'
        return
    }

    Write-Step '2/4' 'Migracije: REV revizije, REV dozvole i LAB-07 prevodi...'
    if ($SkipMigrations) {
        Write-Host '  Preskoceno (-SkipMigrations).' -ForegroundColor Yellow
    }
    else {
        if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { throw 'Nema dotnet komande: instaliraj .NET 10 SDK.' }
        # Promenljive vaze samo za ovaj proces; na kraju se vracaju stare vrednosti.
        foreach ($name in 'ConnectionStrings__Laboratories', 'REVISION_SECURITY_MIGRATION_CONNECTION_STRING', 'ConnectionStrings__LabVisibility') {
            $savedVariables[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
            [Environment]::SetEnvironmentVariable($name, $connection, 'Process')
        }
        & dotnet tool restore
        if ($LASTEXITCODE -ne 0) { throw 'dotnet tool restore nije uspeo.' }
        Invoke-Ef @('--context', 'LaboratoriesDbContext',
            '--project', 'backend/Platform.Laboratories.Infrastructure',
            '--startup-project', 'backend/Platform.Laboratories.Infrastructure')
        Invoke-Ef @('--context', 'LabLocalizationDbContext',
            '--project', 'backend/Platform.LabLocalization',
            '--startup-project', 'backend/Platform.LabLocalization')
        Invoke-Ef @('--context', 'RevisionSecurityDbContext',
            '--project', 'backend/Platform.Api',
            '--startup-project', 'backend/Platform.Api')
        Invoke-Ef @('--context', 'LabVisibilityDbContext',
            '--project', 'backend/Platform.LabVisibility',
            '--startup-project', 'backend/Platform.LabVisibility')
        Write-Host '  Migracije su primenjene.' -ForegroundColor Green
    }

    Write-Step '3/4' 'Upis podataka (scripts/lab07/seed.sql)...'
    Invoke-PsqlFile $envValues $containerId (Join-Path $PSScriptRoot 'seed.sql')
    Write-Host '  Gotovo.' -ForegroundColor Green

    Write-Step '4/4' 'Provera podataka u bazi...'
    $revisions = @(Invoke-Psql $envValues @"
SELECT r."Id", CASE r."Status" WHEN 0 THEN 'Draft' WHEN 2 THEN 'Published' ELSE r."Status"::text END,
       COALESCE((SELECT o."Number"::text FROM laboratories."ReviewOperations" o
                 WHERE o."RevisionId" = r."Id" AND o."Number" IS NOT NULL), '-')
FROM laboratories."LabRevisions" r
WHERE r."Id" IN ('$publishedRevision', '$draftRevision') ORDER BY r."Status" DESC;
"@)
    $translations = @(Invoke-Psql $envValues @"
SELECT revision_id, language, title FROM lab_localization.translations
WHERE revision_id IN ('$publishedRevision', '$draftRevision') ORDER BY revision_id, language;
"@)
    $visibility = @(Invoke-Psql $envValues "SELECT state FROM lab_visibility.lab_public_content WHERE lab_id = '$lab';")
    Write-Host '  Revizije laboratorije 7777... (id | stanje | REV broj):'
    $revisions | ForEach-Object { Write-Host "    $_" }
    Write-Host '  Prevodi (revizija | jezik | naslov):'
    $translations | ForEach-Object { Write-Host "    $_" }

    if ($revisions.Count -lt 2) { throw "Ocekivane 2 revizije (objavljena i nacrt), pronadjeno $($revisions.Count)." }
    if ($translations.Count -lt 1) { throw 'Ocekivan engleski prevod objavljene revizije, nije pronadjen.' }
    Write-Host "  Vidljivost (lab_visibility): $($visibility -join ', ')"
    if ($visibility.Count -ne 1 -or $visibility[0] -ne 'Published') {
        throw 'Javni sadrzaj demo laboratorije nije Published u lab_visibility; student ne bi video LAB-07 sadrzaj.'
    }

    Write-Host ''
    Write-Host 'LAB-07 seed PASS: objavljena revizija, engleski prevod i nacrt su u bazi.' -ForegroundColor Green
    foreach ($name in 'ConnectionStrings__Laboratories', 'ConnectionStrings__LabVisibility') {
        $present = (Get-Content -LiteralPath (Join-Path $root '.env') |
            Where-Object { $_ -match "^\s*$name\s*=" }).Count -gt 0
        if (-not $present) {
            Write-Host ''
            Write-Host "API treba da cita ove podatke iz baze. Dodaj u .env ovaj red (kao ConnectionStrings__Identity):" -ForegroundColor Yellow
            Write-Host "  $name=Host=127.0.0.1;Port=5432;Database=`${POSTGRES_DB};Username=`${POSTGRES_USER};Password=`${POSTGRES_PASSWORD}"
        }
    }
    Write-Host 'Zatim pokreni API (cd backend/Platform.Api; dotnet run --urls http://localhost:5080) i frontend.'
    Write-Host "Prikaz: laboratorija $lab, jezik sr ili en (ista revizija i evaluator). Nacrt za prevod: $draftRevision."
}
finally {
    foreach ($name in $savedVariables.Keys) {
        [Environment]::SetEnvironmentVariable($name, $savedVariables[$name], 'Process')
    }
    Pop-Location
}
