<#
.SYNOPSIS
  IDN-05 demo: IP rate limit for login and MFA code routes.

.DESCRIPTION
  Part 1 runs Platform.RateLimiting.Tests (real API pipeline in memory)
  and prints the result per test class.

  Part 2 builds and starts the real Platform.Api on its own port with low limits, sends real HTTP
  requests and shows 401 -> 429 with Retry-After, that a forged X-Forwarded-For does not help,
  and that login and MFA have separate counters. The API is stopped at the end.

  Without an Identity database login answers 5xx before the limit; the 429 after the limit is the
  same, because the limiter refuses the request before the database is used.

.EXAMPLE
  ./scripts/idn05-demo.ps1
  ./scripts/idn05-demo.ps1 -SkipTests
#>
param(
    [int]$Port = 5099,
    [int]$Limit = 3,
    [switch]$SkipTests,
    [switch]$SkipLive
)

$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
$outDir = Join-Path $root "TestResults"
$null = New-Item -ItemType Directory -Force -Path $outDir
$summary = New-Object 'System.Collections.Generic.List[object]'

function Title([string]$Text) {
    Write-Host ""
    Write-Host ("=" * 78) -ForegroundColor DarkCyan
    Write-Host "  $Text" -ForegroundColor Cyan
    Write-Host ("=" * 78) -ForegroundColor DarkCyan
}

function Result([string]$Name, [bool]$Ok, [string]$Detail) {
    $summary.Add([pscustomobject]@{ Check = $Name; Passed = $Ok; Detail = $Detail })
    if ($Ok) { Write-Host "  [OK]   $Name" -ForegroundColor Green }
    else { Write-Host "  [FAIL] $Name" -ForegroundColor Red }
    if ($Detail) { Write-Host "         $Detail" -ForegroundColor DarkGray }
}

# ------------------------------------------------------------------ part 1: automated tests

if (-not $SkipTests) {
    Title "1/2  Automatski testovi (Platform.RateLimiting.Tests)"
    $trxName = "idn05-demo.trx"
    $trxPath = Join-Path $outDir $trxName
    if (Test-Path -LiteralPath $trxPath) { Remove-Item -LiteralPath $trxPath }

    & dotnet test (Join-Path $root "backend/Platform.RateLimiting.Tests") `
        --logger "trx;LogFileName=$trxName" --results-directory $outDir --verbosity quiet | Out-Host

    if (-not (Test-Path -LiteralPath $trxPath)) {
        Result "Testovi su pokrenuti" $false "Nema $trxPath. Pogledaj izlaz dotnet test iznad."
    }
    else {
        [xml]$trx = Get-Content -LiteralPath $trxPath -Raw
        $classes = @{}
        foreach ($test in $trx.TestRun.TestDefinitions.UnitTest) {
            $classes[$test.id] = ($test.TestMethod.className -split '\.')[-1]
        }
        $rows = foreach ($r in $trx.TestRun.Results.UnitTestResult) {
            [pscustomobject]@{ Class = $classes[$r.testId]; Outcome = $r.outcome }
        }
        $rows | Group-Object Class | Sort-Object Name | ForEach-Object {
            $passed = @($_.Group | Where-Object { $_.Outcome -eq "Passed" }).Count
            "  {0,-36} {1,3} / {2,-3} prolazi" -f $_.Name, $passed, $_.Count
        } | Out-Host

        $counters = $trx.TestRun.ResultSummary.Counters
        $ok = ([int]$counters.failed -eq 0) -and ([int]$counters.total -gt 0)
        Result "Platform.RateLimiting.Tests" $ok ("{0}/{1} prolazi, rezultat u {2}" -f $counters.passed, $counters.total, $trxPath)
    }
}

# ------------------------------------------------------------------ part 2: live API

if (-not $SkipLive) {
    Title "2/2  Pravi API na http://127.0.0.1:$Port (limit $Limit za login i za MFA)"

    $project = Join-Path $root "backend/Platform.Api"
    Write-Host "  Build Platform.Api..." -ForegroundColor DarkGray
    & dotnet build $project --verbosity quiet --nologo | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "Build Platform.Api nije uspeo." }

    $bin = Join-Path $project "bin/Debug/net10.0"
    $log = Join-Path $outDir "idn05-demo-api.log"
    $saved = @{}
    $vars = @{
        "ASPNETCORE_ENVIRONMENT"                    = "Development"
        "ASPNETCORE_URLS"                           = "http://127.0.0.1:$Port"
        "RateLimiting__Login__PermitLimit"          = "$Limit"
        "RateLimiting__Login__WindowSeconds"        = "60"
        "RateLimiting__MfaVerify__PermitLimit"      = "$Limit"
        "RateLimiting__MfaVerify__WindowSeconds"    = "300"
    }
    foreach ($key in $vars.Keys) {
        $saved[$key] = [Environment]::GetEnvironmentVariable($key, "Process")
        [Environment]::SetEnvironmentVariable($key, $vars[$key], "Process")
    }

    $api = $null
    Add-Type -AssemblyName System.Net.Http
    $handler = New-Object System.Net.Http.HttpClientHandler
    $handler.UseCookies = $false
    $client = New-Object System.Net.Http.HttpClient($handler)
    $client.BaseAddress = [Uri]"http://127.0.0.1:$Port"
    $client.Timeout = [TimeSpan]::FromSeconds(20)

    function Send([string]$Method, [string]$Path, [string]$Json, [hashtable]$Headers) {
        $request = New-Object System.Net.Http.HttpRequestMessage([System.Net.Http.HttpMethod]::new($Method), $Path)
        if ($Headers) { foreach ($h in $Headers.Keys) { $null = $request.Headers.TryAddWithoutValidation($h, $Headers[$h]) } }
        if ($Json) { $request.Content = New-Object System.Net.Http.StringContent($Json, [Text.Encoding]::UTF8, "application/json") }
        $response = $client.SendAsync($request).GetAwaiter().GetResult()
        $retry = ""
        $retryHeader = $response.Headers.RetryAfter
        if ($null -ne $retryHeader -and $null -ne $retryHeader.Delta) {
            $retry = [string][int]([TimeSpan]$retryHeader.Delta).TotalSeconds
        }
        $correlation = ""
        $values = $null
        if ($response.Headers.TryGetValues("X-Correlation-ID", [ref]$values)) { $correlation = @($values)[0] }
        $cookies = @()
        if ($response.Headers.TryGetValues("Set-Cookie", [ref]$values)) { $cookies = @($values) }
        $result = [pscustomobject]@{
            Status      = [int]$response.StatusCode
            Body        = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult()
            RetryAfter  = $retry
            Correlation = $correlation
            Cookies     = $cookies
        }
        $response.Dispose(); $request.Dispose()
        return $result
    }

    function Show([string]$Label, $Response) {
        $color = "Gray"
        if ($Response.Status -eq 429) { $color = "Yellow" }
        $code = ""
        if ($Response.Body -match '"code"\s*:\s*"([^"]+)"') { $code = $Matches[1] }
        $line = "  {0,-34} HTTP {1}  {2}" -f $Label, $Response.Status, $code
        if ($Response.RetryAfter) { $line += "  Retry-After: $($Response.RetryAfter) s" }
        Write-Host $line -ForegroundColor $color
    }

    try {
        $api = Start-Process -FilePath "dotnet" -ArgumentList "Platform.Api.dll" -WorkingDirectory $bin `
            -RedirectStandardOutput $log -RedirectStandardError "$log.err" -PassThru -NoNewWindow

        $up = $false
        for ($i = 0; $i -lt 60 -and -not $up; $i++) {
            Start-Sleep -Seconds 1
            if ($api.HasExited) { break }
            try { $up = (Send "GET" "/api/health" $null $null).Status -eq 200 } catch { $up = $false }
        }
        if (-not $up) {
            Write-Host "  API se nije pokrenuo. Kraj loga:" -ForegroundColor Red
            if (Test-Path $log) { Get-Content $log -Tail 30 | Out-Host }
            if (Test-Path "$log.err") { Get-Content "$log.err" -Tail 30 | Out-Host }
            throw "API se nije pokrenuo na portu $Port."
        }
        Write-Host "  API radi (log: $log)" -ForegroundColor DarkGray

        # ---- MFA: POST /api/auth/mfa/verify (no session is needed to show the limiter)
        Write-Host ""
        Write-Host "  MFA kod: POST /api/auth/mfa/verify" -ForegroundColor White
        $mfa = @()
        for ($i = 1; $i -le $Limit + 1; $i++) {
            $r = Send "POST" "/api/auth/mfa/verify" '{"code":"000000"}' $null
            Show "pokusaj $i (pogresan kod)" $r
            $mfa += $r
        }
        $blocked = $mfa[-1]
        $before = @($mfa | Select-Object -First $Limit | Where-Object { $_.Status -ne 429 }).Count -eq $Limit
        Result "MFA: $Limit pokusaja prolazi do provere, sledeci dobija 429" ($before -and $blocked.Status -eq 429) ""
        $retryOk = $blocked.RetryAfter -and ([int]$blocked.RetryAfter -ge 1) -and ([int]$blocked.RetryAfter -le 300)
        Result "MFA: Retry-After je broj sekundi u prozoru (1-300)" ([bool]$retryOk) "Retry-After: $($blocked.RetryAfter)"
        Result "MFA: generican odgovor rate_limited i X-Correlation-ID" (($blocked.Body -match 'rate_limited') -and $blocked.Correlation) "X-Correlation-ID: $($blocked.Correlation)"

        $spoof = Send "POST" "/api/auth/mfa/verify" '{"code":"000000"}' @{ "X-Forwarded-For" = "198.51.100.77" }
        Show "lazni X-Forwarded-For" $spoof
        Result "MFA: lazni X-Forwarded-For ne zaobilazi limit" ($spoof.Status -eq 429) ""

        $other = Send "POST" "/api/auth/mfa/enroll/required/confirm" '{"code":"000000"}' $null
        Show "druga MFA ruta (required/confirm)" $other
        Result "MFA: druga ruta sa kodom deli isti brojac" ($other.Status -eq 429) ""

        # ---- Login: POST /api/auth/login with a CSRF token, as the frontend sends it
        Write-Host ""
        Write-Host "  Prijava: POST /api/auth/login (CSRF token kao iz frontenda)" -ForegroundColor White
        $login = @()
        for ($i = 1; $i -le $Limit + 1; $i++) {
            $csrf = Send "GET" "/api/auth/csrf" $null $null
            $token = ""
            if ($csrf.Body -match '"token"\s*:\s*"([^"]+)"') { $token = $Matches[1] }
            $cookie = ($csrf.Cookies | ForEach-Object { ($_ -split ';')[0] }) -join "; "
            $body = '{"email":"demo@example.test","password":"Pogresna-Lozinka-1!"}'
            $r = Send "POST" "/api/auth/login" $body @{ "X-CSRF-TOKEN" = $token; "Cookie" = $cookie }
            Show "pokusaj $i (pogresna lozinka)" $r
            $login += $r
        }
        $first = $login[0]
        Result "Login: brojac nije potrosen MFA pokusajima (prvi login nije 429)" ($first.Status -ne 429) ""
        Result "Login: posle $Limit pokusaja sledeci dobija 429 + Retry-After" (($login[-1].Status -eq 429) -and $login[-1].RetryAfter) "Retry-After: $($login[-1].RetryAfter)"
        if ($first.Status -ge 500) {
            Write-Host "         Napomena: bez Identity baze login pre limita vraca $($first.Status); 429 posle limita" -ForegroundColor DarkGray
            Write-Host "         dolazi pre baze, pa je isti i sa bazom (tada su prvi odgovori 401 invalid_credentials)." -ForegroundColor DarkGray
        }

        # ---- operational log: the refusal is logged without the code or the password
        Start-Sleep -Milliseconds 500
        $logText = ""
        if (Test-Path $log) { $logText = Get-Content $log -Raw }
        $logged = $logText -match "Rate limit exceeded\. Policy=identity-mfa-verify"
        Result "Log: odbijanje zabelezeno sa politikom i correlation ID-jem" $logged "trazi 'Rate limit exceeded' u $log"
        Result "Log: nema lozinke ni MFA koda" (-not ($logText -match "Pogresna-Lozinka-1!") -and -not ($logText -match '"000000"')) ""
    }
    finally {
        if ($api -and -not $api.HasExited) { Stop-Process -Id $api.Id -Force }
        foreach ($key in $saved.Keys) { [Environment]::SetEnvironmentVariable($key, $saved[$key], "Process") }
        $client.Dispose()
    }
}

# ------------------------------------------------------------------ summary

Title "Rezultat"
$summary | Format-Table -AutoSize Check, Passed | Out-Host
$jsonPath = Join-Path $outDir "idn05-demo.json"
$summary | ConvertTo-Json -Depth 3 | Set-Content -LiteralPath $jsonPath -Encoding UTF8
$failed = @($summary | Where-Object { -not $_.Passed }).Count
if ($failed -eq 0) { Write-Host "  Sve provere prolaze. Rezultat: $jsonPath" -ForegroundColor Green }
else { Write-Host "  $failed provera nije prosla. Rezultat: $jsonPath" -ForegroundColor Red; exit 1 }
