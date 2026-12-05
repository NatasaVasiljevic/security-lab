#requires -Version 5.1
<#
.SYNOPSIS
    Team 21 (ACC-01, ACC-06): creates and seeds an isolated local demonstration database.

.DESCRIPTION
    Development only. Run from a clean checkout:

        pwsh -NoProfile -File scripts/team21/seed-demo.ps1
        powershell -NoProfile -ExecutionPolicy Bypass -File scripts/team21/seed-demo.ps1   (Windows PowerShell 5.1)

    The script never touches the Docker Compose `db` service, the local .env or any other database. It:

    1. Starts a dedicated PostgreSQL 17 container (team21-demo-db, volume team21-demo-pgdata, 127.0.0.1 only).
    2. Creates a deployment role (owner, migrations only) and restricted runtime roles, applies the Identity,
       Courses, Groups, Membership and Audit migrations and runs the repository bootstraps
       (scripts/team21/bootstrap-course-enrollment-lock.sql, scripts/audit/bootstrap-runtime.sql).
    3. Grants the runtime roles only what the verified Team 21 procedure needs, including the five-column
       UPDATE grant on groups."GroupMembers".
    4. Starts the real API once in Development with the existing opt-in seeders (development accounts,
       Team 21 demo courses and ACC-06 groups/material references, ACC-01 teacher membership).
    5. Through the real API (session, CSRF, MFA, Access Control, persistent Audit): the administrator creates
       Student B and the outsider, the teacher enrolls Student A and Student B in OIB-2026, adds them to
       groups A and B and removes the synthetic ACC-06 fixture members from those groups.
    6. Checks the result in the database and prints a summary.

    Generated passwords and the TOTP keys of the demo administrator and teacher are kept only in a local state
    file outside the repository (readable by the current user only). Nothing secret is printed unless
    -ShowLogin is given.

    Running it again adds nothing that already exists. It never deletes data, never restores a removed group
    membership or a revoked course membership, and never changes an existing account role or status.

.PARAMETER Yes
    Skip the confirmation question (explicit opt-in for non-interactive use).
.PARAMETER StartApi
    Start the API for the demo against the seeded database (foreground, Ctrl+C stops it). Seeders stay off.
.PARAMETER ShowLogin
    Print the demo accounts, the demo password and the current MFA codes of admin and teacher.
.PARAMETER NoBuild
    Use the existing Release build of Platform.Api.
#>
[CmdletBinding()]
param(
    [switch]$Yes,
    [switch]$StartApi,
    [switch]$ShowLogin,
    [switch]$NoBuild,
    [ValidateRange(1024, 65535)][int]$DbPort = 55421,
    [ValidateRange(1024, 65535)][int]$ApiPort = 5080,
    [ValidateRange(1024, 65535)][int]$SeedApiPort = 5099,
    [string]$StateDirectory
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0
$OutputEncoding = New-Object System.Text.UTF8Encoding($false)

$RepositoryRoot = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$ApiProjectDirectory = Join-Path $RepositoryRoot 'backend/Platform.Api'
$ApiDll = Join-Path $ApiProjectDirectory 'bin/Release/net10.0/Platform.Api.dll'
if (-not $StateDirectory) {
    $StateDirectory = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'SecurityLab/team21-demo'
}
$StateFile = Join-Path $StateDirectory 'state.json'
$IsWindowsHost = [System.IO.Path]::DirectorySeparatorChar -eq '\'

# Dedicated demo database. The script refuses a container with this name that it did not create.
$Container = 'team21-demo-db'
$Volume = 'team21-demo-pgdata'
$ContainerLabel = 'securitylab.team21-demo=seed'
$Image = 'postgres:17-alpine'
$Database = 'team21_demo'
$Superuser = 'team21_demo_admin'
$Roles = [ordered]@{
    migrator   = 't21demo_migrator'
    identity   = 't21demo_identity'
    membership = 't21demo_membership'
    team21     = 't21demo_team21'
    audit      = 'securitylab_audit_runtime'   # fixed name, created by scripts/audit/bootstrap-runtime.sql
}
$LockOwnerRole = 't21demo_lock_owner'           # NOLOGIN, created by bootstrap-course-enrollment-lock.sql

# Fixed IDs of the existing Development seeders (DevelopmentAccountSeeder, CourseDevelopmentSeed, DemoIds).
$Ids = @{
    Admin          = '11111111-1111-1111-1111-111111111111'
    StudentA       = '22222222-2222-2222-2222-222222222222'
    Teacher        = '44444444-4444-4444-4444-444444444444'
    Blocked        = '55555555-5555-5555-5555-555555555555'
    Course         = '21000000-0000-0000-0000-000000000001'
    ArchivedCourse = '21000000-0000-0000-0000-000000000003'
    GroupA         = '00000000-0000-0000-0000-00000000a00a'
    GroupB         = '00000000-0000-0000-0000-00000000a00b'
    SyntheticA     = '00000000-0000-0000-0000-00000000000a'
    SyntheticB     = '00000000-0000-0000-0000-00000000000b'
    RestrictedToA  = '00000000-0000-0000-0000-00000000d00a'
    CourseWide     = '00000000-0000-0000-0000-00000000d0cc'
}
$SeedAccounts = @(
    @{ Email = 'admin@example.com';   Role = 'Administrator'; Status = 'Active' },
    @{ Email = 'student@example.com'; Role = 'Student';       Status = 'Active' },
    @{ Email = 'teacher@example.com'; Role = 'Teacher';       Status = 'Active' },
    @{ Email = 'blocked@example.com'; Role = 'Student';       Status = 'Blocked' })
$StudentBEmail = 'student-b@example.com'
$OutsiderEmail = 'outsider@example.com'
$CsrfCookie = '__Host-SecurityLab.CsrfToken'

$Warnings = New-Object 'System.Collections.Generic.List[string]'

function Write-Step([string]$Number, [string]$Text) { Write-Host ''; Write-Host "[$Number] $Text" -ForegroundColor Cyan }
function Write-Ok([string]$Text) { Write-Host "  OK    $Text" -ForegroundColor Green }
function Write-Info([string]$Text) { Write-Host "        $Text" -ForegroundColor DarkGray }
function Add-Warning([string]$Text) { $Warnings.Add($Text); Write-Host "  WARN  $Text" -ForegroundColor Yellow }

function Hide-Secrets([string]$Text) {
    return [regex]::Replace($Text, '(?i)(password|pwd)\s*=\s*[^;"\s]*', '$1=***')
}

# Windows PowerShell 5.1 turns redirected native stderr into errors; collect it as text instead.
function Invoke-Native([string]$File, [string[]]$Arguments, [string]$InputText) {
    $ErrorActionPreference = 'Continue'
    if ($PSBoundParameters.ContainsKey('InputText')) { $output = $InputText | & $File @Arguments 2>&1 }
    else { $output = & $File @Arguments 2>&1 }
    return [pscustomobject]@{ Code = $LASTEXITCODE; Lines = @($output | ForEach-Object { "$_" }) }
}

function Get-Value([object]$Object, [string]$Name) {
    if ($null -eq $Object) { return $null }
    foreach ($property in $Object.PSObject.Properties) { if ($property.Name -eq $Name) { return $property.Value } }
    return $null
}

function Assert-Command([string]$Name, [string]$Hint) {
    if (-not (Get-Command $Name -ErrorAction SilentlyContinue)) { throw "'$Name' was not found. $Hint" }
}

function New-RandomHex([int]$Bytes) {
    $buffer = New-Object byte[] $Bytes
    $generator = [System.Security.Cryptography.RandomNumberGenerator]::Create()
    try { $generator.GetBytes($buffer) } finally { $generator.Dispose() }
    return ([BitConverter]::ToString($buffer) -replace '-', '').ToLowerInvariant()
}

# ---------------------------------------------------------------- local state (outside the repository)

function Protect-StateDirectory {
    if (-not (Test-Path -LiteralPath $StateDirectory)) { $null = New-Item -ItemType Directory -Force -Path $StateDirectory }
    if ($IsWindowsHost) {
        $sid = [System.Security.Principal.WindowsIdentity]::GetCurrent().User.Value
        $null = & icacls $StateDirectory /inheritance:r /grant:r "*${sid}:(OI)(CI)F" 2>&1
        if ($LASTEXITCODE -ne 0) { throw "Could not restrict access to $StateDirectory." }
    }
    else {
        & chmod 700 $StateDirectory
        if ($LASTEXITCODE -ne 0) { throw "Could not restrict access to $StateDirectory." }
    }
}

function Read-State {
    if (-not (Test-Path -LiteralPath $StateFile)) { return $null }
    return Get-Content -LiteralPath $StateFile -Raw | ConvertFrom-Json
}

function Save-State($State) {
    Protect-StateDirectory
    $json = $State | ConvertTo-Json -Depth 5
    [System.IO.File]::WriteAllText($StateFile, $json, (New-Object System.Text.UTF8Encoding($false)))
    if (-not $IsWindowsHost) { & chmod 600 $StateFile }
}

function New-State {
    $passwords = [ordered]@{}
    foreach ($key in $Roles.Keys) { $passwords[$Roles[$key]] = New-RandomHex 32 }
    # Meets the IDN-01 policy: upper and lower case, digit, special character, 40 characters.
    return [pscustomobject]@{
        format       = 1
        container    = $Container
        dbPort       = $DbPort
        superuser    = New-RandomHex 32
        roles        = [pscustomobject]$passwords
        demoPassword = 'T21demo!' + (New-RandomHex 16)
        mfa          = [pscustomobject]@{}
        createdAt    = [DateTimeOffset]::UtcNow.ToString('o')
    }
}

function Get-RolePassword($State, [string]$Role) { return $State.roles.$Role }

function New-Connection($State, [string]$Role) {
    return "Host=127.0.0.1;Port=$($State.dbPort);Database=$Database;Username=$Role;Password=$(Get-RolePassword $State $Role);Timeout=5;Pooling=false"
}

# ---------------------------------------------------------------- database access (superuser, inside the container)

function Invoke-Sql([string]$Sql, [string[]]$PassEnvironment = @()) {
    $arguments = @('exec', '-i')
    foreach ($name in $PassEnvironment) { $arguments += @('-e', $name) }
    $arguments += @($Container, 'psql', '-X', '-q', '-At', '-v', 'ON_ERROR_STOP=1', '-U', $Superuser, '-d', $Database)
    $result = Invoke-Native 'docker' $arguments $Sql
    $code = $result.Code
    $lines = @($result.Lines | Where-Object { $_ -ne '' -and $_ -notmatch '^(NOTICE|WARNING):' })
    if ($code -ne 0) { throw ('psql failed: ' + (Hide-Secrets (($lines | Select-Object -Last 5) -join ' | '))) }
    return $lines
}

function Get-ContainerState {
    $names = @(& docker ps -a --filter "name=^/$Container$" --format '{{.Names}}')
    if ($names -notcontains $Container) { return $null }
    # The label is read from JSON: Windows PowerShell 5.1 strips quotes inside native arguments.
    $labels = (& docker inspect --format '{{json .Config.Labels}}' $Container) | ConvertFrom-Json
    $running = (& docker inspect --format '{{.State.Running}}' $Container) -eq 'true'
    return [pscustomobject]@{ Label = "$(Get-Value $labels 'securitylab.team21-demo')"; Running = $running }
}

function Wait-Database {
    $deadline = [DateTime]::UtcNow.AddSeconds(90)
    do {
        # TCP readiness: the image's first-start initialisation server listens only on the socket.
        $ready = (Invoke-Native 'docker' @('exec', $Container, 'pg_isready', '-q', '-h', '127.0.0.1', '-U', $Superuser, '-d', $Database)).Code -eq 0
        if (-not $ready) { Start-Sleep -Seconds 1 }
    } until ($ready -or [DateTime]::UtcNow -ge $deadline)
    if (-not $ready) { throw "PostgreSQL in $Container did not become ready within 90 seconds (docker logs $Container)." }
}

function Start-DemoDatabase($State, [switch]$Create) {
    $current = Get-ContainerState
    if ($null -eq $current) {
        if (-not $Create) { throw "Container $Container does not exist. Run the seed first: scripts/team21/seed-demo.ps1" }
        $volumes = @(& docker volume ls -q --filter "name=^$Volume$")
        if ($volumes -contains $Volume) {
            throw "Docker volume $Volume already exists without the container. The script does not reuse or delete unknown data; inspect it and remove it yourself if it is an old demo volume (docker volume rm $Volume)."
        }
        $previous = $env:POSTGRES_PASSWORD
        try {
            $env:POSTGRES_PASSWORD = $State.superuser
            $null = & docker run --detach --name $Container --label $ContainerLabel --restart unless-stopped `
                --publish "127.0.0.1:$($State.dbPort):5432" --volume "${Volume}:/var/lib/postgresql/data" `
                --env "POSTGRES_USER=$Superuser" --env "POSTGRES_DB=$Database" --env POSTGRES_PASSWORD `
                --env POSTGRES_HOST_AUTH_METHOD=scram-sha-256 $Image
            if ($LASTEXITCODE -ne 0) { throw "docker run failed for $Container (is port $($State.dbPort) free?)." }
        }
        finally { $env:POSTGRES_PASSWORD = $previous }
        Write-Ok "created container $Container (127.0.0.1:$($State.dbPort), volume $Volume)"
    }
    else {
        if ($current.Label -ne 'seed') { throw "A container named $Container exists but was not created by this script. Nothing was changed." }
        if (-not $current.Running) {
            $null = & docker start $Container
            if ($LASTEXITCODE -ne 0) { throw "docker start $Container failed." }
        }
        $binding = "$(& docker port $Container 5432/tcp)"
        if ($binding -notmatch "127\.0\.0\.1:$($State.dbPort)$") { throw "$Container is not published on 127.0.0.1:$($State.dbPort) ($binding)." }
        Write-Ok "using existing container $Container"
    }
    Wait-Database
    $check = @(Invoke-Sql 'SELECT current_database();')
    if ($check[0] -ne $Database) { throw "Unexpected database in $Container." }
}

# ---------------------------------------------------------------- HTTP client with a manual cookie jar

function New-ApiClient([int]$Port) {
    Add-Type -AssemblyName System.Net.Http
    $handler = New-Object System.Net.Http.HttpClientHandler
    $handler.UseCookies = $false
    $handler.AllowAutoRedirect = $false
    $client = New-Object System.Net.Http.HttpClient($handler)
    $client.BaseAddress = [Uri]"http://127.0.0.1:$Port"
    $client.Timeout = [TimeSpan]::FromSeconds(30)
    return $client
}

function Invoke-Api($Client, $Jar, [string]$Method, [string]$Path, $Body) {
    $request = New-Object System.Net.Http.HttpRequestMessage((New-Object System.Net.Http.HttpMethod($Method)), $Path)
    if ($Jar.Count -gt 0) {
        $null = $request.Headers.TryAddWithoutValidation('Cookie', (($Jar.GetEnumerator() | ForEach-Object { '{0}={1}' -f $_.Key, $_.Value }) -join '; '))
    }
    if ($Method -ne 'GET' -and $Jar.ContainsKey($CsrfCookie)) {
        $null = $request.Headers.TryAddWithoutValidation('X-CSRF-TOKEN', [Uri]::UnescapeDataString($Jar[$CsrfCookie]))
    }
    if ($null -ne $Body) {
        $request.Content = New-Object System.Net.Http.StringContent(($Body | ConvertTo-Json -Compress), [System.Text.Encoding]::UTF8, 'application/json')
    }
    $response = $Client.SendAsync($request).GetAwaiter().GetResult()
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
        $text = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult()
        $json = $null
        if ($text -and $text.TrimStart().StartsWith('{')) { try { $json = $text | ConvertFrom-Json } catch { $json = $null } }
        return [pscustomobject]@{ Status = [int]$response.StatusCode; Json = $json }
    }
    finally { $response.Dispose(); $request.Dispose() }
}

# ---------------------------------------------------------------- TOTP (RFC 6238), as an authenticator app computes it

function ConvertFrom-Base32([string]$Text) {
    $alphabet = 'ABCDEFGHIJKLMNOPQRSTUVWXYZ234567'
    $bytes = New-Object 'System.Collections.Generic.List[byte]'
    $buffer = 0; $bits = 0
    foreach ($character in $Text.TrimEnd('=').ToUpperInvariant().ToCharArray()) {
        $index = $alphabet.IndexOf($character)
        if ($index -lt 0) { throw 'The MFA key is not Base32.' }
        $buffer = (($buffer -shl 5) -bor $index) -band 0xFFFF
        $bits += 5
        if ($bits -ge 8) { $bits -= 8; $bytes.Add([byte](($buffer -shr $bits) -band 0xFF)) }
    }
    return $bytes.ToArray()
}

function Get-TimeStep { return [long][Math]::Floor([DateTimeOffset]::UtcNow.ToUnixTimeSeconds() / 30) }

function Get-TotpCode([string]$Secret, [long]$Step) {
    $key = ConvertFrom-Base32 $Secret
    $counter = [BitConverter]::GetBytes($Step)
    if ([BitConverter]::IsLittleEndian) { [Array]::Reverse($counter) }
    $hmac = New-Object System.Security.Cryptography.HMACSHA1(, $key)
    try { $hash = $hmac.ComputeHash($counter) } finally { $hmac.Dispose(); [Array]::Clear($key, 0, $key.Length) }
    $offset = $hash[$hash.Length - 1] -band 0x0F
    $binary = (([int]$hash[$offset] -band 0x7F) -shl 24) -bor ([int]$hash[$offset + 1] -shl 16) -bor ([int]$hash[$offset + 2] -shl 8) -bor [int]$hash[$offset + 3]
    return ($binary % 1000000).ToString().PadLeft(6, '0')
}

$script:LastStep = @{}
function Get-FreshStep([string]$Email) {
    # A code is accepted only once, so never reuse a time step already used for this account.
    $step = Get-TimeStep
    if ($script:LastStep.ContainsKey($Email)) {
        while ($step -le $script:LastStep[$Email]) {
            Write-Info 'waiting for the next MFA time step (up to 30 s)...'
            Start-Sleep -Seconds ([Math]::Max(1, 30 - ([DateTimeOffset]::UtcNow.ToUnixTimeSeconds() % 30)))
            $step = Get-TimeStep
        }
    }
    $script:LastStep[$Email] = $step
    return $step
}

function Connect-Account($Client, $State, [string]$Email) {
    $jar = @{}
    $null = Invoke-Api $Client $jar 'GET' '/api/auth/csrf' $null
    $login = Invoke-Api $Client $jar 'POST' '/api/auth/login' @{ email = $Email; password = $State.demoPassword }
    if ($login.Status -ne 200 -or $null -eq $login.Json) { throw "Login of $Email failed (HTTP $($login.Status))." }
    $enrollmentRequired = [bool](Get-Value $login.Json 'mfaEnrollmentRequired')
    $mfaRequired = [bool](Get-Value $login.Json 'mfaRequired')
    if ($enrollmentRequired) {
        $enroll = Invoke-Api $Client $jar 'POST' '/api/auth/mfa/enroll/required' $null
        $uri = ''
        if ($enroll.Status -eq 200) { $uri = "$(Get-Value $enroll.Json 'uri')" }
        $parameters = @{}
        if ($uri -and $uri.Contains('?')) {
            foreach ($pair in $uri.Substring($uri.IndexOf('?') + 1).Split('&')) {
                $parts = $pair -split '=', 2
                if ($parts.Count -eq 2) { $parameters[$parts[0]] = [Uri]::UnescapeDataString($parts[1]) }
            }
        }
        $supported = $parameters['secret'] -and (-not $parameters['algorithm'] -or $parameters['algorithm'] -eq 'SHA1') `
            -and (-not $parameters['digits'] -or $parameters['digits'] -eq '6') -and (-not $parameters['period'] -or $parameters['period'] -eq '30')
        if (-not $supported) { throw "MFA enrollment of $Email did not return a usable SHA1/6/30 key (HTTP $($enroll.Status))." }
        # Kept only in the protected local state file, so the demo can sign in again (see -ShowLogin).
        $State.mfa | Add-Member -NotePropertyName $Email -NotePropertyValue $parameters['secret'] -Force
        Save-State $State
        $confirm = Invoke-Api $Client $jar 'POST' '/api/auth/mfa/enroll/required/confirm' @{ code = (Get-TotpCode $parameters['secret'] (Get-FreshStep $Email)) }
        if ($confirm.Status -ne 200) { throw "MFA confirmation of $Email failed (HTTP $($confirm.Status))." }
        $mfaRequired = $true
        Write-Ok "$Email enrolled MFA (key kept in the local state file)"
    }
    if ($mfaRequired) {
        $secret = Get-Value $State.mfa $Email
        if (-not $secret) {
            throw "$Email already has MFA from another authenticator, so the script cannot sign in as this account. Nothing else was changed."
        }
        $verify = Invoke-Api $Client $jar 'POST' '/api/auth/mfa/verify' @{ code = (Get-TotpCode $secret (Get-FreshStep $Email)) }
        if ($verify.Status -ne 200) {
            $verify = Invoke-Api $Client $jar 'POST' '/api/auth/mfa/verify' @{ code = (Get-TotpCode $secret (Get-FreshStep $Email)) }
        }
        if ($verify.Status -ne 200) { throw "MFA verification of $Email failed (HTTP $($verify.Status))." }
    }
    $me = Invoke-Api $Client $jar 'GET' '/api/auth/me' $null
    if ($me.Status -ne 200) { throw "$Email has no active session after login (HTTP $($me.Status))." }
    Write-Ok "$Email signed in (real session$(if ($mfaRequired) { ' with MFA' }))"
    return $jar
}

# ---------------------------------------------------------------- API process

$script:SavedEnvironment = @{}
function Set-ProcessVariables([hashtable]$Variables) {
    foreach ($name in $Variables.Keys) {
        if (-not $script:SavedEnvironment.ContainsKey($name)) {
            $script:SavedEnvironment[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
        }
        [Environment]::SetEnvironmentVariable($name, $Variables[$name], 'Process')
    }
}
function Restore-ProcessVariables {
    foreach ($name in @($script:SavedEnvironment.Keys)) { [Environment]::SetEnvironmentVariable($name, $script:SavedEnvironment[$name], 'Process') }
    $script:SavedEnvironment = @{}
}

function Get-ApiVariables($State, [string]$Url, [bool]$Seed, [bool]$IdentitySeed) {
    $seedValue = if ($Seed) { 'true' } else { 'false' }
    $identitySeedValue = if ($IdentitySeed) { 'true' } else { 'false' }
    $variables = @{
        ASPNETCORE_ENVIRONMENT                       = 'Development'
        DOTNET_ENVIRONMENT                           = 'Development'
        ASPNETCORE_URLS                              = $Url
        ConnectionStrings__Identity                  = New-Connection $State $Roles.identity
        ConnectionStrings__Membership                = New-Connection $State $Roles.membership
        ConnectionStrings__Team21                    = New-Connection $State $Roles.team21
        ConnectionStrings__Audit                     = New-Connection $State $Roles.audit
        Identity__Development__MigrateOnStartup      = 'false'
        Membership__Development__MigrateOnStartup    = 'false'
        Identity__Development__SeedOnStartup         = $identitySeedValue
        Membership__Development__SeedOnStartup       = 'false'
        Team21__DemoSeed__Enabled                    = $seedValue
        Team21__SeedTeacherDemo                      = $seedValue
        Identity__Mfa__RequiredForRoles__0           = 'Administrator'
        Identity__Mfa__RequiredForRoles__1           = 'Teacher'
    }
    if ($IdentitySeed) { $variables['Seed__DevelopmentPassword'] = $State.demoPassword }
    return $variables
}

function Assert-PortFree([int]$Port) {
    $listener = New-Object System.Net.Sockets.TcpListener([System.Net.IPAddress]::Loopback, $Port)
    try { $listener.Start() } catch { throw "Port $Port is already in use. Stop the program that uses it or choose another port." }
    finally { try { $listener.Stop() } catch { } }
}

function Assert-UserSecrets {
    # In Development, user-secrets of Platform.Identity override environment variables (Program.cs adds them last),
    # and other connection strings would connect modules to another database. Only key names are read.
    $owned = @('Identity', 'Membership', 'Team21', 'Audit')
    $problems = New-Object 'System.Collections.Generic.List[string]'
    foreach ($store in 'backend/Platform.Identity', 'backend/Platform.Api', 'backend/Team21.Acc.Infrastructure') {
        $listing = Invoke-Native 'dotnet' @('user-secrets', 'list', '--project', (Join-Path $RepositoryRoot $store))
        if ($listing.Code -ne 0) { continue }
        $lines = $listing.Lines; $listing = $null
        foreach ($key in @($lines | Where-Object { $_ -match '^(.+?) = ' } | ForEach-Object { $Matches[1].Trim() })) {
            $isConnection = $key -like 'ConnectionStrings:*'
            if ($store -eq 'backend/Platform.Identity') { $stop = $isConnection -or $key -like 'Seed:*' }
            else { $stop = $isConnection -and ($owned -notcontains $key.Substring('ConnectionStrings:'.Length)) }
            if ($stop) { $problems.Add("$key ($store)") }
        }
        $lines = $null
    }
    if ($problems.Count -gt 0) {
        throw ('These user-secrets would send part of the demo to another database or change the seed password: {0}. Remove them for the demo (dotnet user-secrets remove "<key>" --project <project>).' -f ($problems -join ', '))
    }
}

function Start-Api($State, [int]$Port, [bool]$Seed, [bool]$IdentitySeed, [string]$LogName) {
    if (-not (Test-Path -LiteralPath $ApiDll)) { throw "Release build not found ($ApiDll). Run without -NoBuild." }
    Assert-PortFree $Port
    Set-ProcessVariables (Get-ApiVariables $State "http://127.0.0.1:$Port" $Seed $IdentitySeed)
    $log = Join-Path $StateDirectory $LogName
    # The working directory is outside the repository, so the API does not read a local .env.
    $process = Start-Process -FilePath 'dotnet' -ArgumentList @("`"$ApiDll`"", '--contentRoot', "`"$ApiProjectDirectory`"") `
        -WorkingDirectory $StateDirectory -RedirectStandardOutput $log -RedirectStandardError "$log.err" -PassThru -NoNewWindow
    Restore-ProcessVariables
    $client = New-ApiClient $Port
    $up = $false
    for ($i = 0; $i -lt 120 -and -not $up; $i++) {
        Start-Sleep -Seconds 1
        if ($process.HasExited) { break }
        try { $up = (Invoke-Api $client @{} 'GET' '/api/health' $null).Status -eq 200 } catch { $up = $false }
    }
    if (-not $up) {
        if (-not $process.HasExited) { Stop-Process -Id $process.Id -Force }
        throw "The API did not start on port $Port. Log: $log"
    }
    return [pscustomobject]@{ Process = $process; Client = $client; Log = $log }
}

function Stop-Api($Api) {
    if ($null -eq $Api) { return }
    if ($Api.Client) { $Api.Client.Dispose() }
    if ($Api.Process -and -not $Api.Process.HasExited) { Stop-Process -Id $Api.Process.Id -Force; $Api.Process.WaitForExit() }
}

# ---------------------------------------------------------------- database facts (read-only queries)

function Get-Accounts {
    $rows = Invoke-Sql "SELECT email || '|' || id || '|' || role || '|' || status FROM identity.accounts WHERE email IN ('admin@example.com','student@example.com','teacher@example.com','blocked@example.com','$StudentBEmail','$OutsiderEmail');"
    $map = @{}
    foreach ($row in $rows) { $p = $row.Split('|'); $map[$p[0]] = [pscustomobject]@{ Id = $p[1]; Role = $p[2]; Status = $p[3] } }
    return $map
}

function Get-CourseMembership([string]$AccountId) {
    if (-not $AccountId) { return @() }
    return @(Invoke-Sql "SELECT ""Role"" || '|' || ""Status"" FROM membership.""CourseMembers"" WHERE ""CourseId"" = '$($Ids.Course)' AND ""AccountId"" = '$AccountId';")
}

function Get-GroupMembership([string]$GroupId, [string]$UserId) {
    if (-not $UserId) { return @() }
    return @(Invoke-Sql "SELECT CASE WHEN ""IsDeleted"" THEN 'removed' ELSE 'active' END FROM groups.""GroupMembers"" WHERE ""GroupId"" = '$GroupId' AND ""UserId"" = '$UserId';")
}

function Get-PrivilegeSnapshot {
    return @(Invoke-Sql @"
SELECT grantee || ' ' || table_schema || '.' || table_name || ' ' || privilege_type FROM information_schema.role_table_grants
 WHERE grantee IN ('t21demo_identity','t21demo_membership','t21demo_team21','securitylab_audit_runtime','t21demo_lock_owner')
UNION ALL
SELECT grantee || ' ' || table_schema || '.' || table_name || '.' || column_name || ' ' || privilege_type FROM information_schema.column_privileges
 WHERE grantee IN ('t21demo_identity','t21demo_membership','t21demo_team21','securitylab_audit_runtime','t21demo_lock_owner')
UNION ALL
SELECT rolname || ' super=' || rolsuper || ' createdb=' || rolcreatedb || ' createrole=' || rolcreaterole || ' inherit=' || rolinherit || ' login=' || rolcanlogin
  FROM pg_roles WHERE rolname LIKE 't21demo_%' OR rolname = 'securitylab_audit_runtime'
ORDER BY 1;
"@)
}

# ================================================================ -ShowLogin
if ($ShowLogin) {
    $state = Read-State
    if ($null -eq $state) { throw "No demo state in $StateDirectory. Run the seed first." }
    Write-Host 'Team 21 demo accounts (password is the same for all of them):'
    Write-Host "  password: $($state.demoPassword)"
    foreach ($email in 'admin@example.com', 'teacher@example.com', 'student@example.com', $StudentBEmail, $OutsiderEmail, 'blocked@example.com') {
        $line = "  $email"
        $secret = Get-Value $state.mfa $email
        if ($secret) {
            $remaining = 30 - ([DateTimeOffset]::UtcNow.ToUnixTimeSeconds() % 30)
            $line += "  MFA code now: $(Get-TotpCode $secret (Get-TimeStep)) (valid ~$remaining s; key for an authenticator app: $secret)"
        }
        Write-Host $line
    }
    return
}

# ================================================================ -StartApi
if ($StartApi) {
    Assert-Command 'docker' 'Install and start Docker.'
    Assert-Command 'dotnet' 'Install the .NET 10 SDK.'
    $state = Read-State
    if ($null -eq $state) { throw "No demo state in $StateDirectory. Run the seed first: scripts/team21/seed-demo.ps1" }
    if (-not (Test-Path -LiteralPath $ApiDll)) { throw "Release build not found ($ApiDll). Run the seed (it builds the API) first." }
    Assert-UserSecrets
    Start-DemoDatabase $state
    Assert-PortFree $ApiPort
    Write-Host "Team 21 demo API on http://localhost:$ApiPort (Development, restricted runtime roles, seeders off). Ctrl+C stops it." -ForegroundColor Cyan
    Write-Host 'Frontend in a second terminal: cd frontend; npm ci; npm run dev  ->  http://localhost:5173' -ForegroundColor Cyan
    Set-ProcessVariables (Get-ApiVariables $state "http://localhost:$ApiPort" $false $false)
    Push-Location $StateDirectory
    try { & dotnet $ApiDll --contentRoot $ApiProjectDirectory }
    finally { Pop-Location; Restore-ProcessVariables }
    return
}

# ================================================================ seed
Write-Host 'Team 21 demo seed (ACC-01, ACC-06) - Development only, isolated local database.' -ForegroundColor Cyan
Write-Info "repository: $RepositoryRoot"
Write-Info "database:   container $Container, 127.0.0.1:$DbPort, database $Database (created if missing)"
Write-Info "state:      $StateDirectory (generated passwords and demo MFA keys, current user only)"
if (-not $Yes) {
    $answer = Read-Host 'This creates or updates only the Team 21 demo database above. Type yes to continue'
    if ($answer -ne 'yes') { Write-Host 'Cancelled. Nothing was changed.'; exit 1 }
}

$api = $null
try {
    Write-Step '1/8' 'Prerequisites'
    Assert-Command 'docker' 'Install and start Docker Desktop (Windows/macOS) or Docker Engine (Linux).'
    Assert-Command 'dotnet' 'Install the .NET 10 SDK.'
    if ((Invoke-Native 'docker' @('info', '--format', '{{.ServerVersion}}')).Code -ne 0) { throw 'Docker is not running. Start Docker and try again.' }
    $sdk = "$(& dotnet --version)".Trim()
    if (-not $sdk.StartsWith('10.')) { throw ".NET SDK 10 is required (found $sdk)." }
    if (-not (Test-Path -LiteralPath (Join-Path $RepositoryRoot 'scripts/team21/bootstrap-course-enrollment-lock.sql'))) { throw 'Run the script from a checkout of this repository.' }
    Assert-UserSecrets
    Write-Ok "docker, .NET SDK $sdk, no conflicting user-secrets"

    Write-Step '2/8' 'Local state and dedicated PostgreSQL container'
    $state = Read-State
    if ($null -eq $state) {
        if ($null -ne (Get-ContainerState)) { throw "Container $Container exists but the state file $StateFile is missing, so its passwords are unknown. Nothing was changed." }
        $state = New-State
        Save-State $state
        Write-Ok "new state file $StateFile"
    }
    elseif ($state.dbPort -ne $DbPort -and $PSBoundParameters.ContainsKey('DbPort')) {
        throw "The demo database already uses port $($state.dbPort); -DbPort cannot change it."
    }
    Start-DemoDatabase $state -Create

    Write-Step '3/8' 'Roles: one deployment role, restricted runtime roles'
    $roleSql = New-Object System.Text.StringBuilder
    foreach ($key in 'migrator', 'identity', 'membership', 'team21') {
        $name = $Roles[$key]
        $null = $roleSql.AppendLine("SELECT format('CREATE ROLE %I LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOINHERIT NOREPLICATION NOBYPASSRLS PASSWORD %L', '$name', '$(Get-RolePassword $state $name)') WHERE NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = '$name')")
        $null = $roleSql.AppendLine('\gexec')
    }
    $null = $roleSql.AppendLine(@"
SELECT format('ALTER DATABASE %I OWNER TO t21demo_migrator', current_database()) WHERE (SELECT pg_get_userbyid(datdba) FROM pg_database WHERE datname = current_database()) <> 't21demo_migrator'
\gexec
GRANT CREATE ON SCHEMA public TO t21demo_migrator;
REVOKE ALL ON DATABASE $Database FROM PUBLIC;
GRANT CONNECT ON DATABASE $Database TO t21demo_identity, t21demo_membership, t21demo_team21;
"@)
    $null = Invoke-Sql $roleSql.ToString()
    $roleSql = $null
    Write-Ok 't21demo_migrator (owner), t21demo_identity, t21demo_membership, t21demo_team21'

    Write-Step '4/8' 'Build and migrations (deployment role only)'
    Push-Location $RepositoryRoot
    try {
        if (-not $NoBuild) {
            $out = Invoke-Native 'dotnet' @('tool', 'restore')
            if ($out.Code -ne 0) { $out.Lines | Select-Object -Last 5 | ForEach-Object { Write-Host "  $_" }; throw 'dotnet tool restore failed.' }
            Write-Info 'building backend/Platform.Api (Release)...'
            $out = Invoke-Native 'dotnet' @('build', 'backend/Platform.Api/Platform.Api.csproj', '-c', 'Release', '--nologo', '-v', 'q')
            if ($out.Code -ne 0) { $out.Lines | Select-Object -Last 15 | ForEach-Object { Write-Host "  $_" }; throw 'Build failed. A running API locks its files; stop it first.' }
            Write-Ok 'build'
        }
        $migrator = New-Connection $state $Roles.migrator
        Set-ProcessVariables @{
            ASPNETCORE_ENVIRONMENT                    = 'Development'
            DOTNET_ENVIRONMENT                        = 'Development'
            ConnectionStrings__Identity               = $migrator
            ConnectionStrings__Membership             = $migrator
            ConnectionStrings__Team21                 = $migrator
            ConnectionStrings__Audit                  = $migrator
            AUDIT_MIGRATION_CONNECTION_STRING         = $migrator
            Identity__Development__MigrateOnStartup   = 'false'
            Membership__Development__MigrateOnStartup = 'false'
            Identity__Development__SeedOnStartup      = 'false'
            Membership__Development__SeedOnStartup    = 'false'
            Team21__DemoSeed__Enabled                 = 'false'
            Team21__SeedTeacherDemo                   = 'false'
        }
        $migrator = $null
        $apiProject = 'backend/Platform.Api/Platform.Api.csproj'
        $identityProject = 'backend/Platform.Identity/Platform.Identity.csproj'
        $team21Project = 'backend/Team21.Acc.Infrastructure/Team21.Acc.Infrastructure.csproj'
        $migrations = @(
            @($identityProject, $identityProject, 'PlatformIdentityDbContext'),
            @($identityProject, $apiProject, 'AccountDbContext'),
            @('backend/Platform.Audit/Platform.Audit.csproj', 'backend/Platform.Audit/Platform.Audit.csproj', 'AuditDbContext'),
            @($team21Project, $team21Project, 'CoursesDbContext'),
            @($team21Project, $team21Project, 'GroupsDbContext'),
            @('backend/Platform.Membership/Platform.Membership.csproj', $apiProject, 'MembershipDbContext'))
        foreach ($m in $migrations) {
            $out = Invoke-Native 'dotnet' @('tool', 'run', 'dotnet-ef', 'database', 'update', '--configuration', 'Release', '--no-build', '--project', $m[0], '--startup-project', $m[1], '--context', $m[2])
            if ($out.Code -ne 0) {
                $out.Lines | Select-Object -Last 10 | ForEach-Object { Write-Host ('  ' + (Hide-Secrets $_)) }
                throw "Migration $($m[2]) failed."
            }
            Write-Ok "migration $($m[2])"
        }
    }
    finally { Restore-ProcessVariables; Pop-Location }

    Write-Step '5/8' 'Repository bootstraps and runtime grants'
    $lockOwner = @(Invoke-Sql "SELECT pg_get_userbyid(proowner) FROM pg_proc WHERE oid = 'courses.lock_course_for_enrollment(uuid)'::regprocedure;")
    if ($lockOwner[0] -eq $LockOwnerRole) {
        Write-Ok 'course enrollment lock already bootstrapped'
    }
    else {
        $env:TEAM21_COURSE_LOCK_OWNER = $LockOwnerRole
        $env:MEMBERSHIP_RUNTIME_ROLE = $Roles.membership
        try { $null = Invoke-Sql (Get-Content -Raw -LiteralPath (Join-Path $RepositoryRoot 'scripts/team21/bootstrap-course-enrollment-lock.sql')) @('TEAM21_COURSE_LOCK_OWNER', 'MEMBERSHIP_RUNTIME_ROLE') }
        finally { Remove-Item Env:TEAM21_COURSE_LOCK_OWNER, Env:MEMBERSHIP_RUNTIME_ROLE -ErrorAction SilentlyContinue }
        Write-Ok "scripts/team21/bootstrap-course-enrollment-lock.sql ($LockOwnerRole -> EXECUTE for $($Roles.membership))"
    }
    $env:AUDIT_RUNTIME_PASSWORD = Get-RolePassword $state $Roles.audit
    try { $null = Invoke-Sql (Get-Content -Raw -LiteralPath (Join-Path $RepositoryRoot 'scripts/audit/bootstrap-runtime.sql')) @('AUDIT_RUNTIME_PASSWORD') }
    finally { Remove-Item Env:AUDIT_RUNTIME_PASSWORD -ErrorAction SilentlyContinue }
    Write-Ok 'scripts/audit/bootstrap-runtime.sql (securitylab_audit_runtime: SELECT, INSERT on audit.audit_events)'
    $null = Invoke-Sql @'
-- Runtime grants of the verified Team 21 procedure. No ownership, no DDL, no UPDATE/DELETE/TRUNCATE on Audit.
GRANT USAGE ON SCHEMA identity TO t21demo_identity;
GRANT SELECT ON identity.accounts, identity.sessions, identity.mfa_credentials, identity."__EFMigrationsHistory" TO t21demo_identity;
GRANT INSERT, UPDATE ON identity.accounts, identity.sessions, identity.mfa_credentials TO t21demo_identity;
GRANT USAGE ON SCHEMA membership TO t21demo_membership;
GRANT SELECT ON membership."CourseMembers", membership."__EFMigrationsHistory" TO t21demo_membership;
GRANT INSERT ON membership."CourseMembers" TO t21demo_membership;
GRANT USAGE ON SCHEMA courses, groups TO t21demo_team21;
GRANT SELECT, INSERT ON courses."Courses", groups."Groups", groups."GroupMembers", groups."MaterialAudiences", groups."GroupMaterialAccess" TO t21demo_team21;
GRANT UPDATE ("Status", "ArchivedAt", "ArchivedBy", "UpdatedAt", "UpdatedBy") ON courses."Courses" TO t21demo_team21;
GRANT UPDATE ("IsDeleted", "DeletedAt", "DeletedBy", "UpdatedAt", "UpdatedBy") ON groups."GroupMembers" TO t21demo_team21;
GRANT USAGE ON SCHEMA audit TO t21demo_identity, t21demo_membership, t21demo_team21;
GRANT SELECT, INSERT ON audit.audit_events TO t21demo_identity, t21demo_membership, t21demo_team21;
GRANT SELECT ON audit."__EFMigrationsHistory" TO t21demo_identity, t21demo_membership;
'@
    Write-Ok 'runtime grants (five-column UPDATE on groups."GroupMembers")'

    Write-Step '6/8' 'Preconditions for the seeders'
    $accounts = Get-Accounts
    $present = @($SeedAccounts | Where-Object { $accounts.ContainsKey($_.Email) })
    $runIdentitySeed = $present.Count -eq 0
    if ($present.Count -gt 0 -and $present.Count -lt $SeedAccounts.Count) {
        throw 'Only some of the four development accounts exist. The script does not repair a partly changed demo database.'
    }
    foreach ($definition in $present) {
        $actual = $accounts[$definition.Email]
        if ($actual.Role -ne $definition.Role -or $actual.Status -ne $definition.Status) {
            throw "$($definition.Email) is now $($actual.Role)/$($actual.Status). The development seeder would reset it, so the script stops without changes."
        }
    }
    if ($runIdentitySeed) { Write-Ok 'empty Identity: the development accounts will be created' } else { Write-Ok 'development accounts present and unchanged; their seeder stays off' }

    Write-Step '7/8' 'Seeding through the real API (Development, restricted runtime roles)'
    $api = Start-Api $state $SeedApiPort $true $runIdentitySeed 'seed-api-1.log'
    Write-Ok "API started on http://127.0.0.1:$SeedApiPort (log in the state directory)"
    # Hosted seeders may finish after the server answers /api/health.
    $teacherMember = @()
    for ($i = 0; $i -lt 30; $i++) {
        $teacherMember = @(Get-CourseMembership $Ids.Teacher)
        $groupsReady = @(Invoke-Sql "SELECT count(*) FROM groups.""Groups"" WHERE ""Id"" = '$($Ids.GroupA)';")[0] -eq '1'
        if ($teacherMember.Count -gt 0 -and $groupsReady) { break }
        Start-Sleep -Seconds 1
    }
    if ($teacherMember.Count -eq 0) {
        # The teacher seed needs the course from the Team 21 seed of the same start; one more start is enough.
        Stop-Api $api; $api = $null
        $api = Start-Api $state $SeedApiPort $true $false 'seed-api-2.log'
        for ($i = 0; $i -lt 30 -and $teacherMember.Count -eq 0; $i++) { Start-Sleep -Seconds 1; $teacherMember = @(Get-CourseMembership $Ids.Teacher)}
    }
    if ($teacherMember -notcontains 'Teacher|Active') {
        if ($teacherMember.Count -gt 0) { Add-Warning "teacher@example.com has a non-active OIB-2026 membership ($($teacherMember -join ', ')); it is preserved." }
        else { throw 'The ACC-01 teacher seed did not create the OIB-2026 teacher membership (see seed-api.log).' }
    }
    Write-Ok 'existing seeders: development accounts, OIB-2026/WEB-2026/OIB-2025, ACC-06 groups and material references, OIB-2026 teacher'

    $accounts = Get-Accounts
    $missingAccounts = @($StudentBEmail, $OutsiderEmail | Where-Object { -not $accounts.ContainsKey($_) })
    if ($missingAccounts.Count -gt 0) {
        $admin = Connect-Account $api.Client $state 'admin@example.com'
        foreach ($email in $missingAccounts) {
            $created = Invoke-Api $api.Client $admin 'POST' '/api/admin/accounts' @{ email = $email; password = $state.demoPassword }
            if ($created.Status -ne 201) { throw "The administrator could not create $email (HTTP $($created.Status))." }
            Write-Ok "administrator created $email (POST /api/admin/accounts, 201)"
        }
        $null = Invoke-Api $api.Client $admin 'POST' '/api/auth/logout' $null
        $accounts = Get-Accounts
    }
    else { Write-Ok "$StudentBEmail and $OutsiderEmail already exist" }
    $studentA = $accounts['student@example.com'].Id
    $studentB = $accounts[$StudentBEmail].Id
    $outsider = $accounts[$OutsiderEmail].Id

    $teacherWork = New-Object 'System.Collections.Generic.List[object]'
    foreach ($student in @(@{ Name = 'Student A'; Id = $studentA }, @{ Name = 'Student B'; Id = $studentB })) {
        $rows = @(Get-CourseMembership $student.Id)
        if ($rows.Count -eq 0) { $teacherWork.Add(@{ Kind = 'enroll'; Name = $student.Name; Id = $student.Id }) }
        elseif ($rows -notcontains 'Student|Active') { Add-Warning "$($student.Name) has an OIB-2026 membership that is not an active Student membership ($($rows -join ', ')); it is preserved." }
    }
    foreach ($entry in @(@{ Group = $Ids.GroupA; Label = 'A'; Id = $studentA; Name = 'Student A' }, @{ Group = $Ids.GroupB; Label = 'B'; Id = $studentB; Name = 'Student B' })) {
        $rows = @(Get-GroupMembership $entry.Group $entry.Id)
        if ($rows.Count -eq 0) { $teacherWork.Add(@{ Kind = 'add'; Group = $entry.Group; Label = $entry.Label; Id = $entry.Id; Name = $entry.Name }) }
        elseif ($rows -notcontains 'active') { Add-Warning "$($entry.Name) was removed from group $($entry.Label) earlier; the removal is preserved." }
    }
    foreach ($entry in @(@{ Group = $Ids.GroupA; Label = 'A'; Id = $Ids.SyntheticA }, @{ Group = $Ids.GroupB; Label = 'B'; Id = $Ids.SyntheticB })) {
        if (@(Get-GroupMembership $entry.Group $entry.Id) -contains 'active') {
            $teacherWork.Add(@{ Kind = 'remove'; Group = $entry.Group; Label = $entry.Label; Id = $entry.Id })
        }
    }
    if ($teacherWork.Count -gt 0) {
        $teacher = Connect-Account $api.Client $state 'teacher@example.com'
        foreach ($work in $teacherWork) {
            switch ($work.Kind) {
                'enroll' {
                    $r = Invoke-Api $api.Client $teacher 'POST' "/api/courses/$($Ids.Course)/members" @{ accountId = $work.Id }
                    if ($r.Status -ne 201) { throw "Enrollment of $($work.Name) in OIB-2026 failed (HTTP $($r.Status))." }
                    Write-Ok "teacher enrolled $($work.Name) in OIB-2026 (ACC-02, 201)"
                }
                'add' {
                    $r = Invoke-Api $api.Client $teacher 'POST' "/api/courses/$($Ids.Course)/groups/$($work.Group)/members" @{ userId = $work.Id }
                    if ($r.Status -ne 201) { throw "Adding $($work.Name) to group $($work.Label) failed (HTTP $($r.Status))." }
                    Write-Ok "teacher added $($work.Name) to group $($work.Label) (ACC-06, 201)"
                }
                'remove' {
                    $r = Invoke-Api $api.Client $teacher 'DELETE' "/api/courses/$($Ids.Course)/groups/$($work.Group)/members/$($work.Id)" $null
                    if ($r.Status -ne 204) { throw "Removing the synthetic fixture member from group $($work.Label) failed (HTTP $($r.Status))." }
                    Write-Ok "teacher removed the synthetic fixture member $($work.Id) from group $($work.Label) (logical removal, 204)"
                }
            }
        }
        $null = Invoke-Api $api.Client $teacher 'POST' '/api/auth/logout' $null
    }
    else { Write-Ok 'course and group memberships already complete' }
    Stop-Api $api; $api = $null
    Write-Ok 'seed API stopped'

    Write-Step '8/8' 'Verification in the database'
    $failures = New-Object 'System.Collections.Generic.List[string]'
    function Test-Fact([string]$Name, [bool]$Passed, [string]$Detail) {
        if ($Passed) { Write-Ok "$Name$(if ($Detail) { "  ($Detail)" })" } else { $failures.Add($Name); Write-Host "  FAIL  $Name  ($Detail)" -ForegroundColor Red }
    }
    $accounts = Get-Accounts
    $expectedAccounts = @(
        @('admin@example.com', 'Administrator', 'Active'), @('teacher@example.com', 'Teacher', 'Active'),
        @('student@example.com', 'Student', 'Active'), @($StudentBEmail, 'Student', 'Active'),
        @($OutsiderEmail, 'Student', 'Active'), @('blocked@example.com', 'Student', 'Blocked'))
    foreach ($e in $expectedAccounts) {
        $a = $null; if ($accounts.ContainsKey($e[0])) { $a = $accounts[$e[0]] }
        Test-Fact "account $($e[0]) $($e[1])/$($e[2])" (($null -ne $a) -and $a.Role -eq $e[1] -and $a.Status -eq $e[2]) $(if ($a) { $a.Id } else { 'missing' })
    }
    $courses = @(Invoke-Sql "SELECT ""Code"" || '|' || ""Status"" FROM courses.""Courses"" WHERE ""Id"" IN ('$($Ids.Course)', '$($Ids.ArchivedCourse)') AND NOT ""IsDeleted"" ORDER BY 1;")
    Test-Fact 'course OIB-2026 Active, OIB-2025 Archived' (($courses -contains 'OIB-2026|Active') -and ($courses -contains 'OIB-2025|Archived')) ($courses -join ', ')
    $members = @(Invoke-Sql "SELECT ""AccountId"" || '|' || ""Role"" FROM membership.""CourseMembers"" WHERE ""CourseId"" = '$($Ids.Course)' AND ""Status"" = 'Active';")
    Test-Fact 'OIB-2026 active Teacher: teacher@example.com' ($members -contains "$($Ids.Teacher)|Teacher") ''
    Test-Fact 'OIB-2026 active Students: Student A and Student B' (($members -contains "$studentA|Student") -and ($members -contains "$studentB|Student")) ''
    Test-Fact 'outsider and blocked account are not members of OIB-2026' (-not ($members | Where-Object { $_ -like "$outsider|*" -or $_ -like "$($Ids.Blocked)|*" })) ''
    $groups = @(Invoke-Sql "SELECT ""Id"" || '|' || ""Name"" FROM groups.""Groups"" WHERE ""CourseId"" = '$($Ids.Course)' AND NOT ""IsDeleted"" AND ""Id"" IN ('$($Ids.GroupA)', '$($Ids.GroupB)') ORDER BY 1;")
    Test-Fact 'groups A and B in OIB-2026' (($groups -contains "$($Ids.GroupA)|A") -and ($groups -contains "$($Ids.GroupB)|B")) ''
    $activeA = @(Invoke-Sql "SELECT ""UserId"" FROM groups.""GroupMembers"" WHERE ""GroupId"" = '$($Ids.GroupA)' AND NOT ""IsDeleted"";")
    $activeB = @(Invoke-Sql "SELECT ""UserId"" FROM groups.""GroupMembers"" WHERE ""GroupId"" = '$($Ids.GroupB)' AND NOT ""IsDeleted"";")
    Test-Fact 'group A active members: only Student A' (($activeA.Count -eq 1) -and ($activeA[0] -eq $studentA)) "$($activeA.Count) active"
    Test-Fact 'group B active members: only Student B' (($activeB.Count -eq 1) -and ($activeB[0] -eq $studentB)) "$($activeB.Count) active"
    $restricted = @(Invoke-Sql "SELECT a.""Visibility"" || '|' || coalesce(string_agg(g.""GroupId""::text, ',') FILTER (WHERE NOT g.""IsDeleted""), '') FROM groups.""MaterialAudiences"" a LEFT JOIN groups.""GroupMaterialAccess"" g ON g.""MaterialAudienceId"" = a.""Id"" WHERE a.""MaterialId"" = '$($Ids.RestrictedToA)' AND a.""CourseId"" = '$($Ids.Course)' AND NOT a.""IsDeleted"" GROUP BY a.""Visibility"";")
    Test-Fact "material reference assignment/$($Ids.RestrictedToA) restricted to group A" ($restricted -contains "RestrictedToGroups|$($Ids.GroupA)") ($restricted -join ', ')
    $wide = @(Invoke-Sql "SELECT ""Visibility"" FROM groups.""MaterialAudiences"" WHERE ""MaterialId"" = '$($Ids.CourseWide)' AND ""CourseId"" = '$($Ids.Course)' AND NOT ""IsDeleted"";")
    Test-Fact "material reference assignment/$($Ids.CourseWide) course-wide" ($wide -contains 'CourseWide') ($wide -join ', ')
    $audit = @(Invoke-Sql "SELECT event_type || ' x' || count(*) FROM audit.audit_events WHERE actor_id IN ('$($Ids.Admin)', '$($Ids.Teacher)') AND outcome = 'Success' AND event_type NOT LIKE 'auth.%' AND event_type NOT LIKE 'session.%' AND event_type NOT LIKE 'mfa.%' GROUP BY event_type ORDER BY 1;")
    Test-Fact 'persistent Audit records of the seed mutations' ($audit.Count -gt 0) ($audit -join ', ')
    $grants = @(Invoke-Sql "SELECT count(*) FROM information_schema.role_table_grants WHERE grantee IN ('t21demo_identity','t21demo_membership','t21demo_team21','securitylab_audit_runtime') AND (privilege_type IN ('DELETE','TRUNCATE') OR (table_schema = 'audit' AND privilege_type = 'UPDATE'));")
    Test-Fact 'runtime roles: no DELETE/TRUNCATE, no UPDATE on Audit' ($grants[0] -eq '0') ''
    $state | Add-Member -NotePropertyName lastSeed -NotePropertyValue ([DateTimeOffset]::UtcNow.ToString('o')) -Force
    Save-State $state

    Write-Host ''
    foreach ($w in $Warnings) { Write-Host "WARN  $w" -ForegroundColor Yellow }
    if ($failures.Count -gt 0) {
        Write-Host "Team 21 seed FAIL: $($failures.Count) check(s) failed. Existing data was not changed back; see the warnings above." -ForegroundColor Red
        exit 1
    }
    Write-Host 'Team 21 seed PASS: 6 accounts, OIB-2026 (active) and OIB-2025 (archived), teacher and student memberships, groups A and B, group and course-wide material references.' -ForegroundColor Green
    Write-Host ''
    Write-Host 'Next steps:'
    Write-Host '  Show the demo password and the current MFA codes:  scripts/team21/seed-demo.ps1 -ShowLogin'
    Write-Host '  Start the API (http://localhost:5080):               scripts/team21/seed-demo.ps1 -StartApi'
    Write-Host '  Start the frontend (second terminal):                cd frontend; npm ci; npm run dev   ->  http://localhost:5173'
    exit 0
}
catch {
    Write-Host ''
    Write-Host ('Team 21 seed STOPPED: ' + (Hide-Secrets $_.Exception.Message)) -ForegroundColor Red
    exit 1
}
finally {
    Stop-Api $api
    Restore-ProcessVariables
}
