# Tim 10 (ACC-02, ACC-07): provera kroz pravi API, sa pravom prijavom, MFA-om i CSRF zastitom.
#
#   powershell -ExecutionPolicy Bypass -File scripts/team10/demo.ps1
#
# Pre prvog pokretanja jednom pokreni scripts/team10/seed.ps1. Skripta pokrece sopstveni API
# (Development, port 5092) i zaustavlja ga na kraju; sa -BaseUrl koristi API koji vec radi.
#
# ACC-02: upis studenta (201), ponovni upis (409), blokiran nalog (422), los ulaz (400),
#         tudj kurs i student (403), bez CSRF tokena (403), bez prijave (401).
# ACC-07: dodela (201), dupla dodela (409), nedozvoljena radnja i rok (400), primalac koji nije
#         saradnik (422), saradnik ne moze da delegira (403), pregled, opoziv (204), ponovni
#         opoziv (409), opoziv preko drugog kursa (404), istek posle nekoliko sekundi (Expired).
# Na kraju: audit zapisi o promeni iz baze (audit.audit_events).
#
# MFA: teacher@example.com mora da ima MFA. Ako jos nema, skripta ga upisuje kao aplikacija za kodove
# i kljuc cuva u TestResults/team10/teacher-mfa-secret.txt (Git ga ignorise). Ako je MFA vec upisan
# na drugi nacin, skripta trazi kod iz aplikacije za kodove.
[CmdletBinding()]
param(
    [string]$BaseUrl,
    [int]$Port = 5092,
    [switch]$NoBuild,
    [int]$ExpirySeconds = 40,
    [switch]$SkipExpiry,
    [switch]$SkipDatabase,
    [int]$TimeoutSeconds = 180
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'common.ps1')
$root = Get-Team10Root
$t = $script:Team10
$script:Results = New-Object 'System.Collections.Generic.List[object]'
$script:ApiBase = $null

Add-Type -AssemblyName System.Net.Http
$handler = New-Object System.Net.Http.HttpClientHandler
# Kolacici se salju rucno: sesija i CSRF kolacici imaju Secure, a API lokalno radi preko http-a.
$handler.UseCookies = $false
$handler.AllowAutoRedirect = $false
$script:Http = New-Object System.Net.Http.HttpClient($handler)
$script:Http.Timeout = [TimeSpan]::FromSeconds(30)

function New-Team10Session([string]$Name) {
    return [pscustomobject]@{ Name = $Name; Cookies = @{}; Csrf = $null }
}

function Update-Team10Cookies($Session, $Lines) {
    foreach ($line in @($Lines)) {
        $first = ("$line" -split ';', 2)[0]
        $pair = $first -split '=', 2
        if ($pair.Count -lt 2) { continue }
        $name = $pair[0].Trim()
        $value = $pair[1].Trim()
        if ([string]::IsNullOrEmpty($value) -or ("$line" -match '(?i)expires=[^;]*1970')) {
            $Session.Cookies.Remove($name)
            continue
        }
        $Session.Cookies[$name] = $value
        # Posle prijave i MFA-a server izdaje novi CSRF token vezan za novu sesiju.
        if ($name -eq '__Host-SecurityLab.CsrfToken') { $Session.Csrf = [Uri]::UnescapeDataString($value) }
    }
}

function Invoke-Team10Api($Session, [string]$Method, [string]$Path, $Body, [switch]$WithoutCsrf) {
    $request = New-Object System.Net.Http.HttpRequestMessage([System.Net.Http.HttpMethod]::new($Method), "$($script:ApiBase)$Path")
    if ($null -ne $Session -and $Session.Cookies.Count -gt 0) {
        $cookie = (@($Session.Cookies.Keys) | ForEach-Object { "$_=$($Session.Cookies[$_])" }) -join '; '
        [void]$request.Headers.TryAddWithoutValidation('Cookie', $cookie)
    }
    if ($Method -ne 'GET' -and -not $WithoutCsrf -and $null -ne $Session -and $Session.Csrf) {
        [void]$request.Headers.TryAddWithoutValidation('X-CSRF-TOKEN', $Session.Csrf)
    }
    if ($null -ne $Body) {
        $json = ConvertTo-Json -InputObject $Body -Compress -Depth 5
        $request.Content = New-Object System.Net.Http.StringContent($json, [Text.Encoding]::UTF8, 'application/json')
    }
    $response = $null
    try {
        $response = $script:Http.SendAsync($request).GetAwaiter().GetResult()
        $values = $null
        if ($null -ne $Session -and $response.Headers.TryGetValues('Set-Cookie', [ref]$values)) {
            Update-Team10Cookies $Session $values
        }
        $text = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult()
        $parsed = $null
        if (-not [string]::IsNullOrWhiteSpace($text)) {
            try { $parsed = $text | ConvertFrom-Json } catch { $parsed = $null }
        }
        return [pscustomobject]@{ Status = [int]$response.StatusCode; Text = $text; Json = $parsed }
    }
    finally {
        if ($null -ne $response) { $response.Dispose() }
        $request.Dispose()
    }
}

function Get-Team10Code($Response) {
    if ($null -eq $Response -or $null -eq $Response.Json) { return '' }
    foreach ($name in 'error', 'code') {
        $property = $Response.Json.PSObject.Properties[$name]
        if ($null -ne $property -and $property.Value) { return [string]$property.Value }
    }
    return ''
}

function Add-Team10Check([string]$Id, [string]$Title, [bool]$Ok, [string]$Actual, [string]$Expected) {
    $script:Results.Add([pscustomobject]@{ Id = $Id; Title = $Title; Ok = $Ok; Actual = $Actual })
    if ($Ok) { Write-Host ('  [OK]   {0,-4} {1} -> {2}' -f $Id, $Title, $Actual) -ForegroundColor Green }
    else { Write-Host ('  [FAIL] {0,-4} {1} -> {2} (ocekivano: {3})' -f $Id, $Title, $Actual, $Expected) -ForegroundColor Red }
}

# Kratko znacenje HTTP statusa, da se u ispisu vidi sta odgovor znaci.
function Get-Team10StatusText([int]$Status) {
    switch ($Status) {
        200 { return 'OK: uspesno' }
        201 { return 'Created: napravljeno' }
        204 { return 'No Content: uspesno, bez tela odgovora' }
        400 { return 'Bad Request: neispravan zahtev' }
        401 { return 'Unauthorized: korisnik nije prijavljen' }
        403 { return 'Forbidden: prijavljen, ali nema pravo' }
        404 { return 'Not Found: ne postoji ili ne sme da se zna da postoji' }
        409 { return 'Conflict: sukob sa postojecim stanjem' }
        422 { return 'Unprocessable Entity: zahtev je ispravan, ali podaci ne ispunjavaju pravilo' }
        429 { return 'Too Many Requests: previse zahteva' }
        500 { return 'Internal Server Error: neocekivana greska' }
        503 { return 'Service Unavailable: izvor podataka trenutno ne radi' }
        default { return '' }
    }
}

function Test-Team10Step([string]$Id, [string]$Title, $Response, [int[]]$Status, [string]$Code) {
    $actualCode = Get-Team10Code $Response
    $ok = $Status -contains $Response.Status
    if ($ok -and $Code) { $ok = ($actualCode -eq $Code) }
    $actual = "HTTP $($Response.Status)"
    if ($actualCode) { $actual += " $actualCode" }
    $meaning = Get-Team10StatusText $Response.Status
    if ($meaning) { $actual += " ($meaning)" }
    $expected = ($Status -join ' ili ')
    if ($Code) { $expected += " $Code" }
    Add-Team10Check $Id $Title $ok $actual $expected
    if (-not $ok -and $Response.Text) { Write-Host "         $($Response.Text)" -ForegroundColor DarkGray }
}

function Get-Team10SecretPath {
    return (Join-Path $root 'TestResults/team10/teacher-mfa-secret.txt')
}

function Wait-Team10NextStep([long]$After) {
    while ((Get-Team10TotpStep) -le $After) { Start-Sleep -Milliseconds 500 }
}

function Complete-Team10Mfa($Session, [string]$Secret) {
    for ($attempt = 1; $attempt -le 4; $attempt++) {
        $step = Get-Team10TotpStep
        if ($Secret) { $code = Get-Team10TotpCode $Secret $step }
        else { $code = (Read-Host "  Unesi sestocifreni MFA kod za $($Session.Name) iz aplikacije za kodove").Trim() }
        $verify = Invoke-Team10Api $Session 'POST' '/api/auth/mfa/verify' @{ code = $code }
        if ($verify.Status -eq 200) { return }
        if ($verify.Status -eq 429) { throw 'Previse MFA pokusaja (HTTP 429). Sacekaj nekoliko minuta i pokreni ponovo.' }
        if ($Secret) {
            # Kod iz istog 30-sekundnog intervala server ne prima dvaput; posle drugog neuspeha kljuc ne vazi.
            if ($attempt -ge 2) {
                Write-Host '  Sacuvani MFA kljuc ne odgovara nalogu (MFA je upisan na drugi nacin).' -ForegroundColor Yellow
                $Secret = $null
            }
            else { Wait-Team10NextStep $step }
        }
        else { Write-Host "  Kod nije prihvacen (HTTP $($verify.Status)). Pokusaj ponovo." -ForegroundColor Yellow }
    }
    throw "MFA provera za $($Session.Name) nije uspela."
}

function Connect-Team10Account([string]$Email, [string]$Password) {
    $session = New-Team10Session $Email
    $csrf = Invoke-Team10Api $session 'GET' '/api/auth/csrf' $null
    if ($csrf.Status -ne 200 -or $null -eq $csrf.Json -or -not $csrf.Json.token) {
        throw "GET /api/auth/csrf nije uspeo: HTTP $($csrf.Status)"
    }
    $session.Csrf = [string]$csrf.Json.token

    $login = Invoke-Team10Api $session 'POST' '/api/auth/login' @{ email = $Email; password = $Password }
    if ($login.Status -eq 503) {
        throw 'Prijava vraca 503 login_unavailable: Audit uloga nije podesena. Pokreni scripts/audit/bootstrap-runtime.ps1, pa ponovo ovu skriptu.'
    }
    if ($login.Status -ne 200) { throw "Prijava $Email nije uspela: HTTP $($login.Status) $($login.Text)" }

    $secretPath = Get-Team10SecretPath
    if ($login.Json.mfaEnrollmentRequired) {
        Write-Host "  $Email nema MFA, a uloga ga trazi: skripta ga upisuje kao aplikacija za kodove." -ForegroundColor DarkGray
        $enroll = Invoke-Team10Api $session 'POST' '/api/auth/mfa/enroll/required' $null
        if ($enroll.Status -ne 200) { throw "Upis MFA-a nije uspeo: HTTP $($enroll.Status) $($enroll.Text)" }
        $secret = Get-Team10SecretFromUri ([string]$enroll.Json.uri)
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $secretPath) | Out-Null
        Set-Content -LiteralPath $secretPath -Value $secret -Encoding Ascii
        $step = Get-Team10TotpStep
        $confirm = Invoke-Team10Api $session 'POST' '/api/auth/mfa/enroll/required/confirm' @{ code = (Get-Team10TotpCode $secret $step) }
        if ($confirm.Status -ne 200) { throw "Potvrda MFA upisa nije uspela: HTTP $($confirm.Status) $($confirm.Text)" }
        Write-Host "  MFA je upisan; kljuc je u $secretPath. Ceka se sledeci kod (do 30 s)..." -ForegroundColor DarkGray
        Wait-Team10NextStep $step
        Complete-Team10Mfa $session $secret
    }
    elseif ($login.Json.mfaRequired) {
        $secret = $null
        if (Test-Path -LiteralPath $secretPath) { $secret = (Get-Content -LiteralPath $secretPath -Raw).Trim() }
        Complete-Team10Mfa $session $secret
    }

    $me = Invoke-Team10Api $session 'GET' '/api/auth/me' $null
    if ($me.Status -ne 200 -or $null -eq $me.Json -or $me.Json.level -ne 'Active') {
        throw "Sesija za $Email nije aktivna: HTTP $($me.Status) $($me.Text)"
    }
    Write-Host "  Prijavljen: $Email (sesija Active)" -ForegroundColor DarkGray
    return $session
}

function Find-Team10Delegation($Response, [string]$Id) {
    if ($null -eq $Response.Json) { return $null }
    return (@($Response.Json.delegations) | Where-Object { $null -ne $_ -and [string]$_.id -eq $Id } | Select-Object -First 1)
}

function Get-Team10UtcText([TimeSpan]$Offset) {
    return [DateTime]::UtcNow.Add($Offset).ToString('o', [Globalization.CultureInfo]::InvariantCulture)
}

Push-Location $root
$api = $null
$log = $null
$sessions = @()
try {
    $envValues = Read-Team10Env $root
    $password = $envValues['Seed__DevelopmentPassword']

    $useDatabase = -not $SkipDatabase
    if ($useDatabase -and -not (Get-Command docker -ErrorAction SilentlyContinue)) {
        Write-Host 'Docker nije pronadjen: provere u bazi se preskacu.' -ForegroundColor Yellow
        $useDatabase = $false
    }
    if ($useDatabase) {
        Initialize-Team10Compose
        Wait-Team10Database
        if ((Get-Team10MembershipCount $envValues) -lt 3) {
            throw 'U bazi nema probnih clanstava za ACC-02 i ACC-07. Prvo pokreni: powershell -ExecutionPolicy Bypass -File scripts/team10/seed.ps1'
        }
    }

    if ($BaseUrl) {
        $script:ApiBase = $BaseUrl.TrimEnd('/')
        Write-Host "Koristi se API koji vec radi: $($script:ApiBase)" -ForegroundColor DarkGray
        Write-Host 'On mora da ima ConnectionStrings__Membership i ConnectionStrings__Team21 (vidi docs/components/ACC-02-ACC-07-pokretanje.md).' -ForegroundColor DarkGray
    }
    else {
        Write-Team10Step '0.' "Pokretanje API-ja (Development, port $Port)..."
        if (-not $NoBuild) { Invoke-Team10Build $root }
        Assert-Team10PortFree $Port
        $logDirectory = Join-Path $root 'TestResults/team10'
        New-Item -ItemType Directory -Force -Path $logDirectory | Out-Null
        $log = Join-Path $logDirectory 'demo-api.log'
        $script:ApiBase = "http://127.0.0.1:$Port"
        $api = Start-Team10Api $root $Port (Get-Team10ApiVariables $envValues) $log
        if (-not (Wait-Team10Api $script:ApiBase $api $TimeoutSeconds)) {
            Show-Team10ApiLog $log
            throw 'API se nije pokrenuo.'
        }
        Write-Host "  API radi na $($script:ApiBase)" -ForegroundColor DarkGray
    }

    Write-Team10Step '1.' 'Prijava: prava sesija, CSRF token i MFA za nastavnika'
    $teacher = Connect-Team10Account 'teacher@example.com' $password
    $sessions += $teacher
    $student = Connect-Team10Account 'student@example.com' $password
    $sessions += $student

    # ------------------------------------------------------------------ ACC-02
    Write-Team10Step '2.' 'ACC-02 Dodela studenta kursu OIB-2026 (kriterijum: isti aktivan clan se ne upisuje dvaput)'
    $members = "/api/courses/$($t.OibCourse)/members"
    $first = Invoke-Team10Api $teacher 'POST' $members @{ accountId = $t.Student }
    Test-Team10Step 'A1' 'Nastavnik upisuje student@example.com' $first @(201, 409)
    if ($first.Status -eq 409) {
        Write-Host '         (student je upisan u ranijem pokretanju; upis se ne ponavlja, istorija ostaje)' -ForegroundColor DarkGray
    }
    Test-Team10Step 'A2' 'Ponovni upis istog studenta' (Invoke-Team10Api $teacher 'POST' $members @{ accountId = $t.Student }) 409 'already_enrolled'
    Test-Team10Step 'A3' 'Upis blokiranog naloga blocked@example.com' (Invoke-Team10Api $teacher 'POST' $members @{ accountId = $t.Blocked }) 422 'account_not_eligible'
    Test-Team10Step 'A4' 'Zahtev bez accountId' (Invoke-Team10Api $teacher 'POST' $members @{}) 400 'invalid_input'
    Test-Team10Step 'A5' 'Upis u kurs na kome pozivalac nije nastavnik (OIB-2025)' (Invoke-Team10Api $teacher 'POST' "/api/courses/$($t.ArchivedCourse)/members" @{ accountId = $t.Student }) 403
    Test-Team10Step 'A6' 'Student pokusava da upisuje' (Invoke-Team10Api $student 'POST' $members @{ accountId = $t.Student }) 403
    Test-Team10Step 'A7' 'Zahtev bez CSRF tokena (SEC-03)' (Invoke-Team10Api $teacher 'POST' $members @{ accountId = $t.Student } -WithoutCsrf) 403 'csrf_invalid'
    Test-Team10Step 'A8' 'Zahtev bez prijave' (Invoke-Team10Api $null 'POST' $members @{ accountId = $t.Student }) 401

    # ------------------------------------------------------------------ ACC-07
    Write-Team10Step '3.' 'ACC-07 Privremena delegirana dozvola na kursu WEB-2026 (saradnik: student@example.com)'
    $delegations = "/api/courses/$($t.WebCourse)/delegations"
    $action = 'audit.events.read'
    # Aktivna delegacija iz ranijeg pokretanja dala bi 409 na prvoj dodeli, pa se prvo opoziva.
    $before = Invoke-Team10Api $teacher 'GET' $delegations $null
    if ($before.Status -eq 200 -and $null -ne $before.Json) {
        foreach ($old in @($before.Json.delegations)) {
            if ($null -ne $old -and $old.state -eq 'Active' -and [string]$old.granteeId -eq $t.Student -and $old.action -eq $action) {
                $null = Invoke-Team10Api $teacher 'POST' "$delegations/$($old.id)/revoke" $null
                Write-Host "  Priprema: opozvana aktivna delegacija iz ranijeg pokretanja ($($old.id))." -ForegroundColor DarkGray
            }
        }
    }

    $grantBody = @{ granteeId = $t.Student; action = $action; expiresAt = (Get-Team10UtcText ([TimeSpan]::FromDays(7))) }
    $grant = Invoke-Team10Api $teacher 'POST' $delegations $grantBody
    Test-Team10Step 'D1' "Nastavnik daje saradniku $action na 7 dana" $grant 201
    $delegationId = $null
    if ($grant.Status -eq 201 -and $null -ne $grant.Json) { $delegationId = [string]$grant.Json.id }
    Test-Team10Step 'D2' 'Ista radnja istom saradniku jos jednom' (Invoke-Team10Api $teacher 'POST' $delegations $grantBody) 409 'delegation_already_active'
    Test-Team10Step 'D3' 'Radnja koja se ne delegira (lab.read)' (Invoke-Team10Api $teacher 'POST' $delegations @{ granteeId = $t.Student; action = 'lab.read'; expiresAt = $grantBody.expiresAt }) 400 'invalid_input'
    Test-Team10Step 'D4' 'Rok u proslosti' (Invoke-Team10Api $teacher 'POST' $delegations @{ granteeId = $t.Student; action = $action; expiresAt = (Get-Team10UtcText ([TimeSpan]::FromHours(-1))) }) 400 'invalid_input'
    Test-Team10Step 'D5' 'Rok duzi od 90 dana' (Invoke-Team10Api $teacher 'POST' $delegations @{ granteeId = $t.Student; action = $action; expiresAt = (Get-Team10UtcText ([TimeSpan]::FromDays(120))) }) 400 'invalid_input'
    Test-Team10Step 'D6' 'Nastavnik delegira sam sebi' (Invoke-Team10Api $teacher 'POST' $delegations @{ granteeId = $t.Teacher; action = $action; expiresAt = $grantBody.expiresAt }) 400 'invalid_input'
    Test-Team10Step 'D7' 'Primalac nije saradnik kursa (blocked@example.com)' (Invoke-Team10Api $teacher 'POST' $delegations @{ granteeId = $t.Blocked; action = $action; expiresAt = $grantBody.expiresAt }) 422 'grantee_not_eligible'
    Test-Team10Step 'D8' 'Saradnik pokusava sam sebi da da pravo' (Invoke-Team10Api $student 'POST' $delegations $grantBody) 403
    Test-Team10Step 'D9' 'Saradnik pokusava da vidi delegacije kursa' (Invoke-Team10Api $student 'GET' $delegations $null) 403

    $list = Invoke-Team10Api $teacher 'GET' $delegations $null
    Test-Team10Step 'D10' 'Nastavnik vidi delegacije kursa' $list 200
    $item = Find-Team10Delegation $list $delegationId
    $state = '(nema u pregledu)'
    if ($null -ne $item) { $state = [string]$item.state }
    Add-Team10Check 'D11' 'Nova delegacija u pregledu' ($state -eq 'Active') "state $state" 'state Active'

    if ($delegationId) {
        Test-Team10Step 'D12' 'Opoziv preko drugog kursa (OIB-2026), IDOR' (Invoke-Team10Api $teacher 'POST' "/api/courses/$($t.OibCourse)/delegations/$delegationId/revoke" $null) 404 'not_found'
        Test-Team10Step 'D13' 'Opoziv delegacije' (Invoke-Team10Api $teacher 'POST' "$delegations/$delegationId/revoke" $null) 204
        Test-Team10Step 'D14' 'Ponovni opoziv' (Invoke-Team10Api $teacher 'POST' "$delegations/$delegationId/revoke" $null) 409 'delegation_not_active'
        $item = Find-Team10Delegation (Invoke-Team10Api $teacher 'GET' $delegations $null) $delegationId
        $state = '(nema u pregledu)'
        if ($null -ne $item) { $state = [string]$item.state }
        Add-Team10Check 'D15' 'Opozvana delegacija ostaje u pregledu (zapis se ne brise)' ($state -eq 'Revoked') "state $state" 'state Revoked'
    }

    $shortId = $null
    if (-not $SkipExpiry) {
        Write-Team10Step '4.' "ACC-07 Istek: delegacija koja vazi $ExpirySeconds s (kriterijum: po isteku pravo prestaje)"
        $short = Invoke-Team10Api $teacher 'POST' $delegations @{ granteeId = $t.Student; action = $action; expiresAt = (Get-Team10UtcText ([TimeSpan]::FromSeconds($ExpirySeconds))) }
        Test-Team10Step 'E1' "Dodela na $ExpirySeconds s" $short 201
        if ($short.Status -eq 201 -and $null -ne $short.Json) {
            $shortId = [string]$short.Json.id
            $item = Find-Team10Delegation (Invoke-Team10Api $teacher 'GET' $delegations $null) $shortId
            $state = '(nema u pregledu)'
            if ($null -ne $item) { $state = [string]$item.state }
            Add-Team10Check 'E2' 'Pre isteka' ($state -eq 'Active') "state $state" 'state Active'
            Write-Host "  Ceka se istek ($($ExpirySeconds + 3) s)..." -ForegroundColor DarkGray
            Start-Sleep -Seconds ($ExpirySeconds + 3)
            $item = Find-Team10Delegation (Invoke-Team10Api $teacher 'GET' $delegations $null) $shortId
            $state = '(nema u pregledu)'
            if ($null -ne $item) { $state = [string]$item.state }
            Add-Team10Check 'E3' 'Posle isteka (serversko vreme)' ($state -eq 'Expired') "state $state" 'state Expired'
            Test-Team10Step 'E4' 'Istekla delegacija se ne moze opozvati' (Invoke-Team10Api $teacher 'POST' "$delegations/$shortId/revoke" $null) 409 'delegation_not_active'
        }
    }

    # ------------------------------------------------------------------ audit
    if ($useDatabase) {
        Write-Team10Step '5.' 'Zapis o promeni: audit dogadjaji u bazi (audit.audit_events)'
        $rows = @(Invoke-Team10Psql $envValues @"
SELECT to_char(occurred_at AT TIME ZONE 'UTC', 'YYYY-MM-DD HH24:MI:SS'), event_type, actor_kind,
       coalesce(details->>'newRole', details->>'action', ''), coalesce(details->>'delegationId', '')
FROM audit.audit_events
WHERE course_id IN ('$($t.OibCourse)', '$($t.WebCourse)')
  AND event_type IN ('course.member.role.changed', 'course.delegation.granted', 'course.delegation.revoked', 'course.delegation.expired')
ORDER BY occurred_at DESC LIMIT 12;
"@)
        Write-Host '  Poslednji dogadjaji (UTC | dogadjaj | akter | uloga ili radnja | delegacija):'
        $rows | ForEach-Object { Write-Host "    $_" }

        $enrolled = @(Invoke-Team10Psql $envValues @"
SELECT count(*) FROM audit.audit_events
WHERE event_type = 'course.member.role.changed' AND course_id = '$($t.OibCourse)' AND resource_id = '$($t.Student)';
"@)
        Add-Team10Check 'L1' 'Upis studenta je u auditu (course.member.role.changed)' ([int]$enrolled[0] -ge 1) "$($enrolled[0]) zapis(a)" 'bar 1'

        if ($delegationId) {
            $changes = @(Invoke-Team10Psql $envValues @"
SELECT event_type || '=' || count(*) FROM audit.audit_events
WHERE details->>'delegationId' = '$delegationId' GROUP BY event_type ORDER BY event_type;
"@)
            $joined = ($changes -join ', ')
            $ok = ($changes -contains 'course.delegation.granted=1') -and ($changes -contains 'course.delegation.revoked=1')
            Add-Team10Check 'L2' 'Dodela i opoziv su u auditu po jednom' $ok $joined 'granted=1, revoked=1'
        }
        if ($shortId) {
            $expired = @(Invoke-Team10Psql $envValues @"
SELECT count(*) FROM audit.audit_events WHERE event_type = 'course.delegation.expired' AND details->>'delegationId' = '$shortId';
"@)
            if ([int]$expired[0] -ge 1) { Write-Host '  Istek je vec upisan u audit (course.delegation.expired).' -ForegroundColor Green }
            else {
                Write-Host '  Istek u audit upisuje pozadinski posao na svakih 5 minuta (pravo prestaje odmah, bez njega).' -ForegroundColor DarkGray
                Write-Host "  Provera kasnije: SELECT * FROM audit.audit_events WHERE details->>'delegationId' = '$shortId';" -ForegroundColor DarkGray
            }
        }
    }

    $failed = @($script:Results | Where-Object { -not $_.Ok })
    Write-Host ''
    if ($failed.Count -gt 0) {
        throw ("Team 10 demo FAIL: {0} od {1} provera nije proslo ({2})." -f $failed.Count, $script:Results.Count, (($failed | ForEach-Object { $_.Id }) -join ', '))
    }
    Write-Host ("Team 10 demo PASS: {0}/{0} provera (ACC-02 i ACC-07)." -f $script:Results.Count) -ForegroundColor Green
    Write-Host 'Napomena: da saradnik sa delegacijom zaista dobija i gubi pristup proverava test DelegatedAuditReadHttpTests (Docker),' -ForegroundColor DarkGray
    Write-Host 'jer u Development-u Access cita probne podatke drugih timova umesto clanstava iz baze.' -ForegroundColor DarkGray
}
finally {
    foreach ($session in $sessions) {
        try { $null = Invoke-Team10Api $session 'POST' '/api/auth/logout' $null } catch { }
    }
    if ($null -ne $api) {
        Stop-Team10Api $api
        Write-Host "API je zaustavljen. Log: $log"
    }
    Pop-Location
}
