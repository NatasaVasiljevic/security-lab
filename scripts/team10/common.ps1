# Tim 10 (ACC-02, ACC-07): zajednicke funkcije za seed.ps1 i demo.ps1.
# Samo za lokalni razvoj: nikad ne usmeravaj ove skripte na deljenu ili produkcionu bazu.
# Fajl je namerno samo ASCII, da ga Windows PowerShell 5.1 ispravno procita i bez BOM-a.

# Probni podaci: nalozi iz Identity seed-a (pri pokretanju projekta), kursevi i clanstva iz scripts/team10/seed.sql.
$script:Team10 = @{
    OibCourse      = '21000000-0000-0000-0000-000000000001' # OIB-2026, aktivan
    WebCourse      = '21000000-0000-0000-0000-000000000002' # WEB-2026, aktivan
    ArchivedCourse = '21000000-0000-0000-0000-000000000003' # OIB-2025, arhiviran
    Admin          = '11111111-1111-1111-1111-111111111111' # admin@example.com
    Student        = '22222222-2222-2222-2222-222222222222' # student@example.com (na WEB-2026 je saradnik)
    Teacher        = '44444444-4444-4444-4444-444444444444' # teacher@example.com
    Blocked        = '55555555-5555-5555-5555-555555555555' # blocked@example.com
}

function Get-Team10Root {
    return (Split-Path -Parent (Split-Path -Parent $PSScriptRoot))
}

function Write-Team10Step([string]$Number, [string]$Text) {
    Write-Host ''
    Write-Host "$Number $Text" -ForegroundColor Cyan
}

function Read-Team10Env([string]$Root) {
    $path = Join-Path $Root '.env'
    if (-not (Test-Path -LiteralPath $path)) {
        throw "Nema fajla .env u $Root. Kopiraj .env.example u .env i postavi POSTGRES_PASSWORD i Seed__DevelopmentPassword."
    }
    $values = @{}
    foreach ($line in Get-Content -LiteralPath $path) {
        $trimmed = $line.Trim()
        if ($trimmed -eq '' -or $trimmed.StartsWith('#') -or -not $trimmed.Contains('=')) { continue }
        $parts = $trimmed.Split([char[]]@('='), 2)
        $values[$parts[0].Trim()] = $parts[1].Trim().Trim('"', "'")
    }
    foreach ($key in 'POSTGRES_USER', 'POSTGRES_DB', 'POSTGRES_PASSWORD', 'Seed__DevelopmentPassword') {
        if (-not $values.ContainsKey($key) -or [string]::IsNullOrWhiteSpace($values[$key])) {
            throw "U .env nedostaje $key (vidi .env.example)."
        }
        if ($values[$key] -like 'CHANGE_ME*') {
            throw "U .env postavi svoju vrednost za $key (sada je CHANGE_ME...)."
        }
    }
    return $values
}

# Ista baza za Identity, Audit, Membership i Tim 21: zakljucavanje kursa i audit idu u istu transakciju.
function Get-Team10ConnectionString([hashtable]$EnvValues) {
    $builder = New-Object System.Data.Common.DbConnectionStringBuilder
    $builder['Host'] = '127.0.0.1'
    $builder['Port'] = '5432'
    $builder['Database'] = $EnvValues['POSTGRES_DB']
    $builder['Username'] = $EnvValues['POSTGRES_USER']
    $builder['Password'] = $EnvValues['POSTGRES_PASSWORD']
    return $builder.ConnectionString
}

# Promenljive koje dobija samo API koji pokrene demo.ps1. Nista se ne upisuje na disk ni u Git.
# ConnectionStrings__Team21 mora ovako: Tim 21 ga cita pre nego sto API ucita .env.
# Demo seed-ovi aplikacije ostaju iskljuceni: podaci dolaze iz scripts/team10/seed.sql.
function Get-Team10ApiVariables([hashtable]$EnvValues) {
    $connection = Get-Team10ConnectionString $EnvValues
    return @{
        'ASPNETCORE_ENVIRONMENT'        = 'Development'
        'ConnectionStrings__Membership' = $connection
        'ConnectionStrings__Team21'     = $connection
    }
}

function Set-Team10Variables([hashtable]$Variables) {
    $saved = @{}
    foreach ($key in $Variables.Keys) {
        $saved[$key] = [Environment]::GetEnvironmentVariable($key, 'Process')
        [Environment]::SetEnvironmentVariable($key, $Variables[$key], 'Process')
    }
    return $saved
}

function Restore-Team10Variables([hashtable]$Saved) {
    foreach ($key in $Saved.Keys) { [Environment]::SetEnvironmentVariable($key, $Saved[$key], 'Process') }
}

function Assert-Team10Command([string]$Name, [string]$Hint) {
    if (-not (Get-Command $Name -ErrorAction SilentlyContinue)) { throw "Nije pronadjen '$Name'. $Hint" }
}

# Docker Desktop ima "docker compose"; starije instalacije samo "docker-compose".
function Initialize-Team10Compose {
    $script:Team10Compose = 'docker compose'
    try {
        & docker compose version *> $null
        if ($LASTEXITCODE -ne 0) { $script:Team10Compose = 'docker-compose' }
    }
    catch { $script:Team10Compose = 'docker-compose' }
}

function Invoke-Team10Compose {
    if ($script:Team10Compose -eq 'docker-compose') { & docker-compose @args } else { & docker compose @args }
}

# SQL ide kroz stdin: Windows PowerShell 5.1 skida navodnike iz argumenata, a imena tabela ih imaju.
function Invoke-Team10Psql([hashtable]$EnvValues, [string]$Sql) {
    $psqlArgs = @('exec', '-T', 'db', 'psql', '-q', '-v', 'ON_ERROR_STOP=1', '-t', '-A', '-F', '|',
        '-U', $EnvValues['POSTGRES_USER'], '-d', $EnvValues['POSTGRES_DB'])
    if ($script:Team10Compose -eq 'docker-compose') { $output = $Sql | & docker-compose @psqlArgs }
    else { $output = $Sql | & docker compose @psqlArgs }
    if ($LASTEXITCODE -ne 0) { throw 'psql nije uspeo.' }
    return @($output | Where-Object { "$_".Trim() -ne '' } | ForEach-Object { "$_".Trim() })
}

# Izvrsava SQL fajl u kontejneru baze. Fajl se kopira u kontejner (docker cp), pa psql cita tacne
# UTF-8 bajtove; kroz stdin bi Windows PowerShell 5.1 pokvario slova kao sto su c i z sa kvacicom.
function Invoke-Team10PsqlFile([hashtable]$EnvValues, [string]$Path) {
    if (-not (Test-Path -LiteralPath $Path)) { throw "Nema fajla $Path." }
    $id = (Invoke-Team10Compose ps -q db | Select-Object -First 1)
    if (-not $id) { throw 'Servis db ne radi (docker compose ps -q db je prazan).' }
    $target = '/tmp/team10-seed.sql'
    & docker cp $Path "$($id):$target"
    if ($LASTEXITCODE -ne 0) { throw 'docker cp nije uspeo.' }
    try {
        Invoke-Team10Compose exec -T db psql -q -v ON_ERROR_STOP=1 -U $EnvValues['POSTGRES_USER'] -d $EnvValues['POSTGRES_DB'] -f $target
        if ($LASTEXITCODE -ne 0) { throw 'seed.sql nije uspeo (poruka iznad).' }
    }
    finally {
        Invoke-Team10Compose exec -T db rm -f $target *> $null
    }
}

# Sta pravi pokretanje projekta, a seed.sql na to racuna. Vraca listu onoga sto nedostaje.
function Get-Team10MissingPrerequisites([hashtable]$EnvValues) {
    $t = $script:Team10
    $row = @(Invoke-Team10Psql $EnvValues @"
SELECT (to_regclass('identity.accounts') IS NOT NULL)::int,
       (to_regclass('membership."CourseMembers"') IS NOT NULL)::int,
       (to_regclass('courses."Courses"') IS NOT NULL)::int,
       (SELECT count(*) FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace
        WHERE n.nspname = 'courses' AND p.proname = 'lock_course_for_enrollment');
"@)[0].Split('|')
    $missing = @()
    if ($row[0] -ne '1') {
        $missing += 'Probni nalozi (Identity): pokreni API jednom (uputstvo, korak 5), sa Seed__DevelopmentPassword u .env.'
    }
    else {
        $count = @(Invoke-Team10Psql $EnvValues @"
SELECT count(*) FROM identity.accounts
WHERE id IN ('$($t.Admin)', '$($t.Student)', '$($t.Teacher)', '$($t.Blocked)');
"@)[0]
        if ($count -ne '4') {
            $missing += "Probni nalozi (Identity): pronadjeno $count od 4. Pokreni API jednom (uputstvo, korak 5), sa Seed__DevelopmentPassword u .env."
        }
    }
    if ($row[1] -ne '1') {
        $missing += 'Sema membership (ACC-02/ACC-07): pokreni API jednom (uputstvo, korak 5) sa ConnectionStrings__Membership u .env.'
    }
    if ($row[2] -ne '1' -or $row[3] -ne '1') {
        $missing += 'Seme Tima 21 (courses): dotnet ef database update za CoursesDbContext i GroupsDbContext (uputstvo, korak 4).'
    }
    return ,$missing
}

# Bez ove uloge prijava vraca 503 login_unavailable (pravi je scripts/audit/bootstrap-runtime.ps1).
function Test-Team10AuditRuntimeRole([hashtable]$EnvValues) {
    try {
        $out = @(Invoke-Team10Psql $EnvValues "SELECT count(*) FROM pg_roles WHERE rolname = 'securitylab_audit_runtime';")
        return ($out.Count -gt 0 -and $out[0] -eq '1')
    }
    catch { return $false }
}

function Wait-Team10Database([int]$TimeoutSeconds = 60) {
    Invoke-Team10Compose up -d db
    if ($LASTEXITCODE -ne 0) {
        throw 'docker compose ne moze da pokrene servis db. Da li radi Docker Desktop? Da li je port 5432 zauzet lokalnim PostgreSQL-om?'
    }
    for ($attempt = 0; $attempt -lt $TimeoutSeconds; $attempt++) {
        $id = (Invoke-Team10Compose ps -q db | Select-Object -First 1)
        if ($id) {
            $status = $null
            try { $status = (& docker inspect --format '{{.State.Health.Status}}' $id) } catch { }
            if ($status -eq 'healthy') { return }
        }
        Start-Sleep -Seconds 1
    }
    throw 'Servis db nije postao healthy.'
}

function Assert-Team10PortFree([int]$Port) {
    $listener = New-Object System.Net.Sockets.TcpListener([System.Net.IPAddress]::Loopback, $Port)
    try { $listener.Start() }
    catch { throw "Port $Port je zauzet; prosledi drugi sa -Port." }
    finally { $listener.Stop() }
}

function Get-Team10ApiDll([string]$Root) {
    return (Join-Path $Root 'backend/Platform.Api/bin/Debug/net10.0/Platform.Api.dll')
}

function Invoke-Team10Build([string]$Root) {
    & dotnet build (Join-Path $Root 'backend/Platform.Api/Platform.Api.csproj') --configuration Debug --nologo
    if ($LASTEXITCODE -ne 0) { throw 'Build Platform.Api nije uspeo.' }
}

# Pokrece izgradjeni DLL (kao CI), pa zaustavljanje procesa zaista zaustavlja API.
function Start-Team10Api([string]$Root, [int]$Port, [hashtable]$Variables, [string]$LogPath) {
    $dll = Get-Team10ApiDll $Root
    if (-not (Test-Path -LiteralPath $dll)) { throw "Nema $dll. Pokreni skriptu bez -NoBuild." }
    $contentRoot = Join-Path $Root 'backend/Platform.Api'
    # Jedan string sa navodnicima: Start-Process ne stavlja navodnike oko putanja sa razmakom.
    $arguments = '"{0}" --contentRoot "{1}" --urls "http://127.0.0.1:{2}"' -f $dll, $contentRoot, $Port
    $saved = Set-Team10Variables $Variables
    try {
        $process = Start-Process -FilePath 'dotnet' -ArgumentList $arguments -PassThru -NoNewWindow `
            -WorkingDirectory $Root -RedirectStandardOutput $LogPath -RedirectStandardError "$LogPath.err"
    }
    finally { Restore-Team10Variables $saved }
    return $process
}

function Wait-Team10Api([string]$BaseUrl, $Process, [int]$TimeoutSeconds) {
    $deadline = [DateTime]::UtcNow.AddSeconds($TimeoutSeconds)
    while ([DateTime]::UtcNow -lt $deadline) {
        if ($null -ne $Process -and $Process.HasExited) { return $false }
        try {
            $response = Invoke-WebRequest -UseBasicParsing -Uri "$BaseUrl/api/health" -TimeoutSec 3
            if ($response.StatusCode -eq 200) { return $true }
        }
        catch { }
        Start-Sleep -Seconds 1
    }
    return $false
}

function Stop-Team10Api($Process) {
    if ($null -ne $Process -and -not $Process.HasExited) {
        Stop-Process -Id $Process.Id -Force -ErrorAction SilentlyContinue
        try { $Process.WaitForExit(10000) | Out-Null } catch { }
    }
}

function Show-Team10ApiLog([string]$LogPath) {
    foreach ($path in $LogPath, "$LogPath.err") {
        if (Test-Path -LiteralPath $path) {
            Write-Host "--- poslednje linije: $path" -ForegroundColor DarkGray
            Get-Content -LiteralPath $path -Tail 25 | Out-Host
        }
    }
}

# Tri aktivna clanstva koja traze provere ACC-02 i ACC-07 (upisuje ih scripts/team10/seed.sql).
function Get-Team10MembershipSql {
    $t = $script:Team10
    return @"
SELECT count(*) FROM membership."CourseMembers"
WHERE "Status" = 'Active' AND (
    ("CourseId" = '$($t.OibCourse)' AND "AccountId" = '$($t.Teacher)' AND "Role" = 'Teacher')
 OR ("CourseId" = '$($t.WebCourse)' AND "AccountId" = '$($t.Teacher)' AND "Role" = 'Teacher')
 OR ("CourseId" = '$($t.WebCourse)' AND "AccountId" = '$($t.Student)' AND "Role" = 'Assistant'));
"@
}

function Get-Team10MembershipCount([hashtable]$EnvValues) {
    try { return [int](Invoke-Team10Psql $EnvValues (Get-Team10MembershipSql) | Select-Object -First 1) }
    catch { return -1 }
}

# --- TOTP (RFC 6238: SHA1, 6 cifara, 30 s), isto kao TotpHelpers u Platform.Identity.

function ConvertFrom-Team10Base32([string]$Text) {
    $alphabet = 'ABCDEFGHIJKLMNOPQRSTUVWXYZ234567'
    $clean = ($Text.ToUpperInvariant() -replace '[\s=]', '')
    $bytes = New-Object 'System.Collections.Generic.List[byte]'
    $buffer = 0
    $bits = 0
    foreach ($character in $clean.ToCharArray()) {
        $index = $alphabet.IndexOf($character)
        if ($index -lt 0) { throw 'MFA kljuc nije ispravan base32.' }
        $buffer = (($buffer -shl 5) -bor $index) -band 0xFFFF
        $bits += 5
        if ($bits -ge 8) {
            $bits -= 8
            $bytes.Add([byte](($buffer -shr $bits) -band 0xFF))
        }
    }
    return ,$bytes.ToArray()
}

function Get-Team10TotpStep {
    return [long][Math]::Floor([DateTimeOffset]::UtcNow.ToUnixTimeSeconds() / 30)
}

function Get-Team10TotpCode([string]$Secret, [long]$Step) {
    $key = ConvertFrom-Team10Base32 $Secret
    $counter = [BitConverter]::GetBytes([long]$Step)
    if ([BitConverter]::IsLittleEndian) { [Array]::Reverse($counter) }
    $hmac = [System.Security.Cryptography.HMACSHA1]::new($key)
    try { $hash = $hmac.ComputeHash($counter) } finally { $hmac.Dispose() }
    $offset = $hash[$hash.Length - 1] -band 0x0F
    $binary = (([int]$hash[$offset] -band 0x7F) -shl 24) -bor (([int]$hash[$offset + 1] -band 0xFF) -shl 16) -bor `
        (([int]$hash[$offset + 2] -band 0xFF) -shl 8) -bor ([int]$hash[$offset + 3] -band 0xFF)
    return ($binary % 1000000).ToString('D6')
}

function Get-Team10SecretFromUri([string]$Uri) {
    $match = [regex]::Match($Uri, '[?&]secret=([^&]+)')
    if (-not $match.Success) { throw 'Odgovor za MFA upis nema kljuc (secret).' }
    return [Uri]::UnescapeDataString($match.Groups[1].Value)
}
