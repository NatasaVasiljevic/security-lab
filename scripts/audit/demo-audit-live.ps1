#requires -Version 5.1
[CmdletBinding()]
param(
    [int]$Port = 5097,
    [switch]$SkipTests,
    [switch]$SkipLive,
    [switch]$NoBuild,
    [switch]$KeepDatabase
)

$ErrorActionPreference = 'Stop'
$repositoryRoot = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$outputDirectory = Join-Path $repositoryRoot 'TestResults'
$null = New-Item -ItemType Directory -Force -Path $outputDirectory
$summary = New-Object 'System.Collections.Generic.List[object]'

$course = 'aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa'
$otherCourse = 'bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb'
$teacherId = '44444444-4444-4444-4444-444444444444'
$studentId = '22222222-2222-2222-2222-222222222222'
$seedWindow = 'from=2026-11-20T00:00:00Z&to=2026-11-21T00:00:00Z'
$csrfReadableCookie = '__Host-SecurityLab.CsrfToken'
$correlationPattern = '^[A-Za-z0-9-]{8,64}$'

function Write-Title([string]$Text) {
    Write-Host ''
    Write-Host ('=' * 78) -ForegroundColor DarkCyan
    Write-Host "  $Text" -ForegroundColor Cyan
    Write-Host ('=' * 78) -ForegroundColor DarkCyan
}

function Add-Result([string]$Name, [bool]$Passed, [string]$Detail) {
    $summary.Add([pscustomobject]@{ Check = $Name; Passed = $Passed; Detail = $Detail })
    if ($Passed) { Write-Host "  [OK]   $Name" -ForegroundColor Green }
    else { Write-Host "  [FAIL] $Name" -ForegroundColor Red }
    if ($Detail) { Write-Host "         $Detail" -ForegroundColor DarkGray }
}

function Test-Status([string]$Name, [int]$Expected, $Response) {
    Add-Result $Name ($Response.Status -eq $Expected) ('expected {0}, got {1}, X-Correlation-ID {2}' -f $Expected, $Response.Status, $Response.CorrelationId)
}

if (-not $SkipTests) {
    Write-Title '1/2  Audit tests (S-14 course audit route, S-10 correlation ID)'
    $testProject = Join-Path $repositoryRoot 'backend/Platform.Audit.Tests'
    & dotnet build $testProject --nologo --verbosity quiet | Out-Null
    if ($LASTEXITCODE -ne 0) {
        Add-Result 'Build Platform.Audit.Tests' $false 'dotnet build failed; run it by hand for the details. A running API locks its files.'
    }
    else {
        foreach ($group in @(
                @{ Name = 'S-14 course audit route (CourseAuditRouteHostTests)'; Filter = 'FullyQualifiedName~CourseAuditRouteHostTests' },
                @{ Name = 'S-10 correlation ID (CorrelationContextTests)'; Filter = 'FullyQualifiedName~CorrelationContextTests' })) {
            $output = & dotnet test $testProject --no-build --nologo --verbosity quiet --filter $group.Filter
            $exitCode = $LASTEXITCODE
            $line = $output | Select-String -Pattern 'Passed!|Failed!|No test matches' | Select-Object -Last 1
            $detail = if ($line) { ($line.Line -replace '\s+-\s+Platform\.Audit\.Tests.*$', '').Trim() } else { 'no test result in the output' }
            Add-Result $group.Name (($exitCode -eq 0) -and ($null -ne $line) -and ($line.Line -match 'Passed!')) $detail
        }
    }
}

function Read-EnvFile([string]$Path) {
    $values = @{}
    foreach ($line in Get-Content -LiteralPath $Path) {
        $separator = $line.IndexOf('=')
        if ($separator -le 0 -or $line.TrimStart().StartsWith('#')) { continue }
        $value = $line.Substring($separator + 1).Trim().Trim('"', "'")
        foreach ($reference in [regex]::Matches($value, '\$\{(\w+)\}')) {
            $replacement = ''
            if ($values.ContainsKey($reference.Groups[1].Value)) { $replacement = $values[$reference.Groups[1].Value] }
            $value = $value.Replace($reference.Value, $replacement)
        }
        $values[$line.Substring(0, $separator).Trim()] = $value
    }
    return $values
}

function Invoke-Psql([string]$Database, [string]$Sql, [string[]]$PassEnvironment) {
    $arguments = @('compose', '--env-file', '.env', 'exec', '-T', '-e', "S19_DEMO_DB=$Database")
    foreach ($name in $PassEnvironment) { $arguments += @('-e', $name) }
    $arguments += @('db', 'sh', '-c', 'psql -v ON_ERROR_STOP=1 -X -q -At -U "$POSTGRES_USER" -d "$S19_DEMO_DB"')
    $output = $Sql | & docker @arguments
    if ($LASTEXITCODE -ne 0) { throw "psql failed in database $Database." }
    return @($output | Where-Object { $_ })
}

function Set-DatabaseName([string]$ConnectionString, [string]$Database) {
    $pattern = '(?i)(^|;)\s*Database\s*=[^;]*'
    if ($ConnectionString -notmatch $pattern) {
        throw 'Each connection string in .env must name its database (Database=...), see .env.example.'
    }
    return [regex]::Replace($ConnectionString, $pattern, ('${1}Database=' + $Database))
}

function Invoke-Api($Jar, [string]$Method, [string]$Path, $Body) {
    $request = New-Object System.Net.Http.HttpRequestMessage([System.Net.Http.HttpMethod]::new($Method), $Path)
    if ($Jar.Count -gt 0) {
        $cookieHeader = ($Jar.GetEnumerator() | ForEach-Object { '{0}={1}' -f $_.Key, $_.Value }) -join '; '
        $null = $request.Headers.TryAddWithoutValidation('Cookie', $cookieHeader)
    }
    if ($Method -ne 'GET' -and $Jar.ContainsKey($csrfReadableCookie)) {
        $null = $request.Headers.TryAddWithoutValidation('X-CSRF-TOKEN', [Uri]::UnescapeDataString($Jar[$csrfReadableCookie]))
    }
    if ($null -ne $Body) {
        $request.Content = New-Object System.Net.Http.StringContent(($Body | ConvertTo-Json -Compress), [System.Text.Encoding]::UTF8, 'application/json')
    }
    $response = $client.SendAsync($request).GetAwaiter().GetResult()
    try {
        $values = $null
        if ($response.Headers.TryGetValues('Set-Cookie', [ref]$values)) {
            foreach ($cookie in $values) {
                $pair = ($cookie -split ';')[0]
                $separator = $pair.IndexOf('=')
                if ($separator -le 0) { continue }
                $name = $pair.Substring(0, $separator).Trim()
                $value = $pair.Substring($separator + 1).Trim()
                if ($value) { $Jar[$name] = $value } else { $Jar.Remove($name) }
            }
        }
        $correlationId = ''
        if ($response.Headers.TryGetValues('X-Correlation-ID', [ref]$values)) { $correlationId = @($values)[0] }
        return [pscustomobject]@{
            Status        = [int]$response.StatusCode
            Body          = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult()
            CorrelationId = $correlationId
        }
    }
    finally {
        $response.Dispose()
        $request.Dispose()
    }
}

function Get-AuditRecords([string]$CorrelationId) {
    if ($CorrelationId -notmatch $correlationPattern) { return }
    Invoke-Psql $database "SELECT event_type, outcome, coalesce(actor_id::text, ''), coalesce(course_id::text, '') FROM audit.audit_events WHERE correlation_id = '$CorrelationId';"
}

function Invoke-SignIn($Jar, [string]$Email) {
    $null = Invoke-Api $Jar 'GET' '/api/auth/csrf' $null
    return Invoke-Api $Jar 'POST' '/api/auth/login' @{ email = $Email; password = $seedPassword }
}

function Get-Items($Response) {
    if ($Response.Status -ne 200) { return @() }
    return @(($Response.Body | ConvertFrom-Json).items)
}

function Get-CorrelationIds($Response) {
    return (@(Get-Items $Response | ForEach-Object { $_.correlationId }) -join ', ')
}

function ConvertFrom-Base32([string]$Text) {
    $alphabet = 'ABCDEFGHIJKLMNOPQRSTUVWXYZ234567'
    $bytes = New-Object 'System.Collections.Generic.List[byte]'
    $buffer = 0
    $bits = 0
    foreach ($character in $Text.TrimEnd('=').ToUpperInvariant().ToCharArray()) {
        $index = $alphabet.IndexOf($character)
        if ($index -lt 0) { throw 'The enrollment key is not Base32.' }
        $buffer = (($buffer -shl 5) -bor $index) -band 0xFFFF
        $bits += 5
        if ($bits -ge 8) {
            $bits -= 8
            $bytes.Add([byte](($buffer -shr $bits) -band 0xFF))
        }
    }
    return $bytes.ToArray()
}

function Get-TimeStep([int]$Period) {
    return [long][Math]::Floor([DateTimeOffset]::UtcNow.ToUnixTimeSeconds() / $Period)
}

function Get-TotpCode([byte[]]$Key, [long]$TimeStep, [int]$Digits) {
    $counter = [BitConverter]::GetBytes($TimeStep)
    if ([BitConverter]::IsLittleEndian) { [Array]::Reverse($counter) }
    $hmac = [System.Security.Cryptography.HMACSHA1]::new($Key)
    try { $hash = $hmac.ComputeHash($counter) } finally { $hmac.Dispose() }
    $offset = $hash[$hash.Length - 1] -band 0x0F
    $binary = (([int]$hash[$offset] -band 0x7F) -shl 24) -bor ([int]$hash[$offset + 1] -shl 16) -bor ([int]$hash[$offset + 2] -shl 8) -bor [int]$hash[$offset + 3]
    return ($binary % [int][Math]::Pow(10, $Digits)).ToString().PadLeft($Digits, '0')
}

if (-not $SkipLive) {
    Write-Title "2/2  Live course audit flow (API on http://127.0.0.1:$Port, temporary database)"
    $api = $null
    $client = $null
    $database = $null
    $mainDatabase = $null
    $savedEnvironment = @{}
    Push-Location $repositoryRoot
    try {
        if (-not (Test-Path -LiteralPath '.env')) {
            throw 'Copy .env.example to .env and set the local passwords first (see docs/DEVELOPMENT.md).'
        }
        $settings = Read-EnvFile (Join-Path $repositoryRoot '.env')
        $mainDatabase = $settings['POSTGRES_DB']
        $seedPassword = $settings['Seed__DevelopmentPassword']
        $runtimePassword = $settings['AUDIT_RUNTIME_PASSWORD']
        if ([string]::IsNullOrWhiteSpace($mainDatabase) -or [string]::IsNullOrWhiteSpace($settings['ConnectionStrings__Identity']) -or [string]::IsNullOrWhiteSpace($settings['ConnectionStrings__Audit'])) {
            throw 'The local .env needs POSTGRES_DB, ConnectionStrings__Identity and ConnectionStrings__Audit (see .env.example).'
        }
        if ([string]::IsNullOrWhiteSpace($seedPassword) -or $seedPassword.StartsWith('CHANGE_ME_')) {
            throw 'Set Seed__DevelopmentPassword in the local .env (see README, step 4).'
        }
        if ($runtimePassword -notmatch '^[A-Za-z0-9_-]{32,}$') {
            throw 'The local .env has no Audit runtime password yet. Run scripts/audit/bootstrap-runtime.ps1 first (README, LAB setup step 3).'
        }

        $connectionKeys = @($settings.Keys | Where-Object { $_ -like 'ConnectionStrings__*' -and -not [string]::IsNullOrWhiteSpace($settings[$_]) } | Sort-Object)
        $connectionNames = @($connectionKeys | ForEach-Object { $_.Substring('ConnectionStrings__'.Length) })
        $secretStores = @('backend/Platform.Identity', 'backend/Platform.Api', 'backend/Team21.Acc.Infrastructure')
        $overriding = New-Object 'System.Collections.Generic.List[string]'
        foreach ($store in $secretStores) {
            $secretLines = @(& dotnet user-secrets list --project (Join-Path $repositoryRoot $store))
            if ($LASTEXITCODE -ne 0) { throw "Could not read the user-secrets of $store." }
            $secretKeys = @($secretLines | Where-Object { $_ -match '^(.+?) = ' } | ForEach-Object { $Matches[1].Trim() })
            $secretLines = $null
            foreach ($key in $secretKeys) {
                $isConnection = $key -like 'ConnectionStrings:*'
                if ($store -eq 'backend/Platform.Identity') { $stops = $isConnection -or $key -eq 'Seed:DevelopmentPassword' }
                else { $stops = $isConnection -and ($connectionNames -notcontains $key.Substring('ConnectionStrings:'.Length)) }
                if ($stops) { $overriding.Add("$key ($store)") }
            }
        }
        if ($overriding.Count -gt 0) {
            throw ('User-secrets set {0}. In Development they would send part of the run to another database or change the seed password. Remove them for the run (dotnet user-secrets remove "<key>" --project <project>) or move them to .env: the script points every connection string from .env at the temporary database.' -f ($overriding -join ', '))
        }
        Add-Result 'No user-secrets send the run to another database or change the seed password' $true ('checked: ' + ($secretStores -join ', '))

        $runningServices = @(docker compose --env-file .env ps --status running --services)
        if ($LASTEXITCODE -ne 0) { throw 'Docker Compose failed. Start Docker Desktop and check the values in .env.' }
        if ($runningServices -notcontains 'db') { throw 'The local database is not running. Start it with: docker compose up -d db' }

        $project = Join-Path $repositoryRoot 'backend/Platform.Api'
        if (-not $NoBuild) {
            Write-Host '  Building Platform.Api...' -ForegroundColor DarkGray
            & dotnet build $project --nologo --verbosity quiet | Out-Null
            if ($LASTEXITCODE -ne 0) { throw 'Build of Platform.Api failed. Stop a running API first, it locks its files.' }
        }

        $database = 'securitylab_s19_demo_' + [Guid]::NewGuid().ToString('N').Substring(0, 8)
        $null = Invoke-Psql $mainDatabase "CREATE DATABASE $database;"
        Add-Result 'Temporary database created in the local db service' $true ('{0}, used by: {1}' -f $database, (($connectionNames | ForEach-Object { "ConnectionStrings:$_" }) -join ', '))

        $variables = @{
            'ASPNETCORE_ENVIRONMENT' = 'Development'
            'ASPNETCORE_URLS'        = "http://127.0.0.1:$Port"
            'AUDIT_RUNTIME_PASSWORD' = $runtimePassword
        }
        foreach ($key in $connectionKeys) { $variables[$key] = Set-DatabaseName $settings[$key] $database }
        foreach ($name in $variables.Keys) {
            $savedEnvironment[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
            [Environment]::SetEnvironmentVariable($name, $variables[$name], 'Process')
        }

        Add-Type -AssemblyName System.Net.Http
        $handler = New-Object System.Net.Http.HttpClientHandler
        $handler.UseCookies = $false
        $handler.AllowAutoRedirect = $false
        $client = New-Object System.Net.Http.HttpClient($handler)
        $client.BaseAddress = [Uri]"http://127.0.0.1:$Port"
        $client.Timeout = [TimeSpan]::FromSeconds(30)

        $log = Join-Path $outputDirectory 's19-demo-api.log'
        $api = Start-Process -FilePath 'dotnet' -ArgumentList 'Platform.Api.dll' -WorkingDirectory (Join-Path $project 'bin/Debug/net10.0') `
            -RedirectStandardOutput $log -RedirectStandardError "$log.err" -PassThru -NoNewWindow
        $up = $false
        for ($i = 0; $i -lt 120 -and -not $up; $i++) {
            Start-Sleep -Seconds 1
            if ($api.HasExited) { break }
            try { $up = (Invoke-Api @{} 'GET' '/api/health' $null).Status -eq 200 } catch { $up = $false }
        }
        if (-not $up) {
            Write-Host '  The API did not start. End of its log:' -ForegroundColor Red
            if (Test-Path -LiteralPath $log) { Get-Content -LiteralPath $log -Tail 30 | Out-Host }
            if (Test-Path -LiteralPath "$log.err") { Get-Content -LiteralPath "$log.err" -Tail 30 | Out-Host }
            throw "The API did not start on port $Port."
        }
        $schemas = @(Invoke-Psql $database "SELECT count(*) FROM pg_namespace WHERE nspname IN ('identity', 'audit');")
        $migrated = $schemas[0] -eq '2'
        Add-Result 'API started in Development and migrated the temporary database' $migrated "log: $log"
        if (-not $migrated) { throw 'The API did not use the temporary database, so the demo stops here.' }

        $null = Invoke-Psql $database (Get-Content -Raw -LiteralPath 'scripts/audit/bootstrap-runtime.sql') @('AUDIT_RUNTIME_PASSWORD')
        $null = Invoke-Psql $database (Get-Content -Raw -LiteralPath 'scripts/audit/seed-dev-events.sql')
        $seeded = @(Invoke-Psql $database "SELECT count(*) FROM audit.audit_events WHERE correlation_id LIKE 'seed-s19-%';")
        Add-Result 'Ten demo events loaded (seed-dev-events.sql)' ($seeded[0] -eq '10') "rows: $($seeded[0])"

        Write-Host ''
        Write-Host '  Without a session' -ForegroundColor White
        $anonymous = Invoke-Api @{} 'GET' "/api/courses/$course/audit-events?$seedWindow" $null
        Test-Status 'Anonymous request is refused' 401 $anonymous
        $bodyId = ''
        if ($anonymous.Body -match '"correlationId"\s*:\s*"([^"]+)"') { $bodyId = $Matches[1] }
        Add-Result 'The error body carries the same correlation ID as the header (S-10)' (($anonymous.CorrelationId -ne '') -and ($bodyId -eq $anonymous.CorrelationId)) "body $bodyId"
        $anonymousRecord = @()
        for ($i = 0; $i -lt 10 -and $anonymousRecord.Count -eq 0; $i++) {
            $anonymousRecord = @(Get-AuditRecords $anonymous.CorrelationId)
            if ($anonymousRecord.Count -eq 0) { Start-Sleep -Milliseconds 500 }
        }
        Add-Result 'The API writes audit records to the temporary database (record of this request found)' ($anonymousRecord.Count -gt 0) ($anonymousRecord -join ' / ')
        if ($anonymousRecord.Count -eq 0) { throw 'The audit record of the anonymous request is not in the temporary database, so the demo stops before any sign-in.' }

        Write-Host ''
        Write-Host '  student@example.com (student of course aaaa)' -ForegroundColor White
        $student = @{}
        $studentLogin = Invoke-SignIn $student 'student@example.com'
        $studentReady = ($studentLogin.Status -eq 200) -and -not ($studentLogin.Body | ConvertFrom-Json).mfaRequired
        Add-Result 'Student signs in (no MFA for this role)' $studentReady "status $($studentLogin.Status)"
        $studentRead = Invoke-Api $student 'GET' "/api/courses/$course/audit-events?$seedWindow" $null
        Test-Status 'Student is refused the course audit' 403 $studentRead

        Write-Host ''
        Write-Host '  teacher@example.com (teacher of course aaaa, not a member of bbbb)' -ForegroundColor White
        $teacher = @{}
        $teacherLogin = Invoke-SignIn $teacher 'teacher@example.com'
        $enrollmentRequired = ($teacherLogin.Status -eq 200) -and ($teacherLogin.Body | ConvertFrom-Json).mfaEnrollmentRequired
        Add-Result 'Teacher signs in; the role requires MFA, so the session is pending (US-19)' $enrollmentRequired "status $($teacherLogin.Status)"

        $teacherReady = $false
        $pending = $null
        if ($enrollmentRequired) {
            $pending = Invoke-Api $teacher 'GET' "/api/courses/$course/audit-events?$seedWindow" $null
            Test-Status 'Teacher is refused before MFA (pending session)' 401 $pending
            $enroll = Invoke-Api $teacher 'POST' '/api/auth/mfa/enroll/required' $null
            $uri = if ($enroll.Status -eq 200) { ($enroll.Body | ConvertFrom-Json).uri } else { '' }
            $parameters = @{}
            if ($uri -and $uri.Contains('?')) {
                foreach ($pair in $uri.Substring($uri.IndexOf('?') + 1).Split('&')) {
                    $parts = $pair -split '=', 2
                    if ($parts.Count -eq 2) { $parameters[$parts[0]] = [Uri]::UnescapeDataString($parts[1]) }
                }
            }
            $period = 30
            $digits = 6
            if ($parameters['period']) { $period = [int]$parameters['period'] }
            if ($parameters['digits']) { $digits = [int]$parameters['digits'] }
            if ($parameters['secret'] -and (-not $parameters['algorithm'] -or $parameters['algorithm'] -eq 'SHA1')) {
                $key = ConvertFrom-Base32 $parameters['secret']
                $parameters.Clear()
                $step = Get-TimeStep $period
                $confirm = Invoke-Api $teacher 'POST' '/api/auth/mfa/enroll/required/confirm' @{ code = (Get-TotpCode $key $step $digits) }
                Write-Host '         A code is accepted only once, so the script waits for the next one...' -ForegroundColor DarkGray
                $deadline = [DateTime]::UtcNow.AddSeconds($period + 5)
                while ((Get-TimeStep $period) -le $step -and [DateTime]::UtcNow -lt $deadline) { Start-Sleep -Milliseconds 500 }
                $verify = Invoke-Api $teacher 'POST' '/api/auth/mfa/verify' @{ code = (Get-TotpCode $key (Get-TimeStep $period) $digits) }
                [Array]::Clear($key, 0, $key.Length)
                $teacherReady = ($confirm.Status -eq 200) -and ($verify.Status -eq 200)
                Add-Result 'Teacher sets up MFA and passes it with the next code' $teacherReady ('enroll {0}, confirm {1}, verify {2}' -f $enroll.Status, $confirm.Status, $verify.Status)
            }
            else {
                Add-Result 'Teacher sets up MFA and passes it with the next code' $false "enroll $($enroll.Status), no usable SHA1 enrollment key"
            }
        }

        if (-not $teacherReady) {
            Add-Result 'Teacher checks' $false 'skipped: the teacher has no active session'
        }
        else {
            $path = "/api/courses/$course/audit-events?$seedWindow"
            $page = Invoke-Api $teacher 'GET' $path $null
            Test-Status 'Teacher reads the audit of course aaaa' 200 $page
            Add-Result 'Exactly the three demo events of course aaaa, newest first' ((Get-CorrelationIds $page) -eq 'seed-s19-0006, seed-s19-0003, seed-s19-0002') (Get-CorrelationIds $page)
            $items = @(Get-Items $page)
            $hidden = @($items | Where-Object { ($_.PSObject.Properties.Name -contains 'details') -or ($_.PSObject.Properties.Name -contains 'schemaVersion') })
            Add-Result 'No event carries details or the schema version' (($items.Count -gt 0) -and ($hidden.Count -eq 0)) ('fields: ' + (@($items | Select-Object -First 1 | ForEach-Object { $_.PSObject.Properties.Name }) -join ', '))

            $denied = Invoke-Api $teacher 'GET' "$path&outcome=denied" $null
            Add-Result 'Filter outcome=denied returns the one denied event' (($denied.Status -eq 200) -and ((Get-CorrelationIds $denied) -eq 'seed-s19-0006')) ("status {0}: {1}" -f $denied.Status, (Get-CorrelationIds $denied))
            $byCorrelation = Invoke-Api $teacher 'GET' "$path&correlationId=seed-s19-0003" $null
            Add-Result 'Filter correlationId=seed-s19-0003 returns that event' (($byCorrelation.Status -eq 200) -and ((Get-CorrelationIds $byCorrelation) -eq 'seed-s19-0003')) ("status {0}: {1}" -f $byCorrelation.Status, (Get-CorrelationIds $byCorrelation))

            $foreign = Invoke-Api $teacher 'GET' "/api/courses/$otherCourse/audit-events?$seedWindow" $null
            Test-Status 'Teacher is refused the audit of course bbbb (not a member)' 403 $foreign

            Write-Host ''
            Write-Host '  What the course audit shows about this run (last 7 days, no from/to)' -ForegroundColor White
            $recent = @(Get-Items (Invoke-Api $teacher 'GET' "/api/courses/$course/audit-events" $null))
            $viewed = @($recent | Where-Object { $_.eventType -eq 'audit.events.viewed' -and $_.correlationId -eq $page.CorrelationId })
            Add-Result 'The view above is recorded as audit.events.viewed with the ID of its response (S-15, S-10)' ($viewed.Count -eq 1) "X-Correlation-ID $($page.CorrelationId)"
            $refusedIds = @($anonymous.CorrelationId, $studentRead.CorrelationId)
            $refused = @($recent | Where-Object { $_.eventType -eq 'access.denied' -and $refusedIds -contains $_.correlationId })
            Add-Result 'The refused anonymous and student requests are recorded as access.denied, each with its own ID' ($refused.Count -eq 2) ($refusedIds -join ', ')

            Write-Host ''
            Write-Host '  Audit records in the database, one per request' -ForegroundColor White
            $expected = @(
                @{ Name = 'anonymous 401'; Id = $anonymous.CorrelationId; Row = "access.denied|Denied||$course" },
                @{ Name = 'student 403'; Id = $studentRead.CorrelationId; Row = "access.denied|Denied|$studentId|$course" },
                @{ Name = 'teacher 401 before MFA'; Id = $pending.CorrelationId; Row = "access.denied|Denied||$course" },
                @{ Name = 'teacher 200'; Id = $page.CorrelationId; Row = "audit.events.viewed|Success|$teacherId|$course" },
                @{ Name = 'teacher 200 outcome filter'; Id = $denied.CorrelationId; Row = "audit.events.viewed|Success|$teacherId|$course" },
                @{ Name = 'teacher 200 correlationId filter'; Id = $byCorrelation.CorrelationId; Row = "audit.events.viewed|Success|$teacherId|$course" },
                @{ Name = 'teacher 403 on bbbb'; Id = $foreign.CorrelationId; Row = "access.denied|Denied|$teacherId|$otherCourse" }
            )
            foreach ($entry in $expected) {
                $found = @(Get-AuditRecords $entry.Id)
                $ok = ($entry.Id -match $correlationPattern) -and ($found.Count -eq 1) -and ($found[0] -eq $entry.Row)
                Add-Result "Record for $($entry.Name): $($entry.Row.Split('|')[0]), same correlation ID" $ok ("{0}: {1}" -f $entry.Id, ($found -join ' / '))
            }
        }
    }
    catch {
        Add-Result 'Live flow stopped' $false $_.Exception.Message
    }
    finally {
        if ($api -and -not $api.HasExited) {
            Stop-Process -Id $api.Id -Force
            $api.WaitForExit()
        }
        foreach ($name in $savedEnvironment.Keys) { [Environment]::SetEnvironmentVariable($name, $savedEnvironment[$name], 'Process') }
        if ($client) { $client.Dispose() }
        if ($database -and $KeepDatabase) {
            Write-Host "  Kept the temporary database $database (-KeepDatabase)." -ForegroundColor Yellow
        }
        elseif ($database) {
            try {
                $null = Invoke-Psql $mainDatabase "DROP DATABASE IF EXISTS $database WITH (FORCE);"
                Write-Host "  The temporary database $database was dropped." -ForegroundColor DarkGray
            }
            catch {
                Write-Warning "Could not drop the temporary database ${database}: $($_.Exception.Message)"
            }
        }
        Pop-Location
    }
}

Write-Title 'Summary'
if ($summary.Count -eq 0) {
    Write-Host '  No checks ran (-SkipTests and -SkipLive together).' -ForegroundColor Red
    exit 1
}
$failed = @($summary | Where-Object { -not $_.Passed })
Write-Host ('  Checks: {0}, passed: {1}, failed: {2}' -f $summary.Count, ($summary.Count - $failed.Count), $failed.Count)
if ($failed.Count -gt 0) {
    $failed | ForEach-Object { Write-Host "  [FAIL] $($_.Check)" -ForegroundColor Red }
    exit 1
}
Write-Host '  S-19 audit demo PASS' -ForegroundColor Green
exit 0
