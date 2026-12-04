<#
.SYNOPSIS
  LAB-03 KT2 demo: vezivanje laboratorije za kurs (kreiranje, otvaranje, preimenovanje, audit).

.DESCRIPTION
  Deo 1 pokrece testove iz Laboratories.Tests po delovima (politike, audit, servis, HTTP)
  i za svaku grupu ispisuje [OK] ili [FAIL]. Tu je i korak 9: student kursa otvara
  objavljenu laboratoriju (200), koji na main-u ne moze uzivo (nema API za objavu, vidi
  docs/components/LAB-03-KT2-DEMO.md).

  Deo 2 prolazi zivi tok kroz API koji vec radi u Development rezimu, sa razvojnim
  zaglavljem X-Test-User (bez lozinki i tokena), i za svaki korak ispisuje ocekivani i
  dobijeni status.

  API se pokrece posebno, sa ukljucenim razvojnim identitetom (od PR #468 je
  podrazumevano iskljucen i radi samo u Development rezimu):
    $env:Laboratories__UseTestIdentity = "true"
    dotnet run --project backend/Platform.Api --launch-profile Platform.Api

.EXAMPLE
  ./scripts/lab03-demo.ps1
  ./scripts/lab03-demo.ps1 -SkipTests
  ./scripts/lab03-demo.ps1 -SkipLive
  ./scripts/lab03-demo.ps1 -BaseUrl http://localhost:5180
#>
param(
    [string]$BaseUrl = "http://localhost:5080",
    [switch]$SkipTests,
    [switch]$SkipLive
)

$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
$testProject = Join-Path $root "backend/Laboratories.Tests"
$summary = New-Object 'System.Collections.Generic.List[object]'

# Demo podaci iz Program.cs (Development).
$course = "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"
$otherCourse = "bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb"
$teacher = "11111111-1111-1111-1111-111111111111:Teacher"
$otherTeacher = "44444444-4444-4444-4444-444444444444:Teacher"
$student = "22222222-2222-2222-2222-222222222222:Student"
$outsider = "33333333-3333-3333-3333-333333333333:Student"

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

function Expect([string]$Name, [int]$Expected, [int]$Actual) {
    Result $Name ($Actual -eq $Expected) "ocekivano $Expected, dobijeno $Actual"
}

# ------------------------------------------------------------------ deo 1: testovi

function Run-Tests([string]$Name, [string]$Filter) {
    # Samo stdout: u Windows PowerShell 5.1 preusmeren stderr (2>&1) uz "Stop" prekida skript.
    $output = & dotnet test $testProject --no-build --nologo --verbosity quiet --filter $Filter
    $line = $output | Select-String -Pattern "Passed!|Failed!|No test matches" | Select-Object -Last 1
    $detail = if ($line) { ($line.Line -replace '\s+-\s+Laboratories\.Tests.*$', '').Trim() } else { "nema rezultata testova" }
    $ok = ($LASTEXITCODE -eq 0) -and ($null -ne $line) -and ($line.Line -match "Passed!")
    Result $Name $ok $detail
}

if (-not $SkipTests) {
    Title "1/2  Automatski testovi (backend/Laboratories.Tests)"
    & dotnet build $testProject --nologo --verbosity quiet | Out-Null
    if ($LASTEXITCODE -ne 0) {
        Result "Build Laboratories.Tests" $false "dotnet build nije uspeo; pokreni ga rucno za detalje."
    }
    else {
        Run-Tests "Politika kreiranja (LabCoursePolicy)" "FullyQualifiedName~LabCoursePolicyTests"
        Run-Tests "Politika otvaranja (LabOpenPolicy)" "FullyQualifiedName~LabOpenPolicyTests"
        Run-Tests "Politika preimenovanja (LabRenamePolicy)" "FullyQualifiedName~LabRenamePolicyTests"
        Run-Tests "Audit odbijanja (draft, alarm, katalog, servis, HTTP)" "FullyQualifiedName~AuditLabAccessAuditTests|FullyQualifiedName~LaboratoryServiceTests.Audit_|FullyQualifiedName~LaboratoriesHttpTests.Audit_"
        Run-Tests "Servis: otvaranje i preimenovanje" "FullyQualifiedName~LaboratoryServiceTests.Open_|FullyQualifiedName~LaboratoryServiceTests.Rename_"
        Run-Tests "HTTP: kreiranje, otvaranje, preimenovanje" "FullyQualifiedName~LaboratoriesHttpTests.PostLabs_|FullyQualifiedName~LaboratoriesHttpTests.GetLabById_|FullyQualifiedName~LaboratoriesHttpTests.PatchLabTitle_"
        Run-Tests "Korak 9: student kursa otvara objavljenu laboratoriju (200)" "FullyQualifiedName~GetLabById_WhenCourseStudentOpensPublishedLab_Returns200"
    }
}

# ------------------------------------------------------------------ deo 2: zivi tok

Add-Type -AssemblyName System.Net.Http
$client = New-Object System.Net.Http.HttpClient

# Salje zahtev i vraca status i telo. Bez izuzetaka: ako API ne odgovori za 10 s
# ili veza ne uspe, status je 0.
function Send([string]$Method, [string]$Path, [string]$User, [string]$Json) {
    $request = [System.Net.Http.HttpRequestMessage]::new([System.Net.Http.HttpMethod]::new($Method), "$BaseUrl$Path")
    if ($User) { [void]$request.Headers.TryAddWithoutValidation("X-Test-User", $User) }
    if ($Json) { $request.Content = [System.Net.Http.StringContent]::new($Json, [System.Text.Encoding]::UTF8, "application/json") }

    $task = $client.SendAsync($request)
    [void][System.Threading.Tasks.Task]::WhenAny($task, [System.Threading.Tasks.Task]::Delay(10000)).GetAwaiter().GetResult()
    if ($task.Status -ne [System.Threading.Tasks.TaskStatus]::RanToCompletion) {
        return [pscustomobject]@{ Status = 0; Body = "" }
    }

    $response = $task.Result
    $body = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult()
    return [pscustomobject]@{ Status = [int]$response.StatusCode; Body = $body }
}

if (-not $SkipLive) {
    Title "2/2  Zivi tok kroz API ($BaseUrl, Development, X-Test-User)"
    Write-Host "  API mora biti pokrenut sa `$env:Laboratories__UseTestIdentity = `"true`" (od PR #468)." -ForegroundColor DarkGray
    $health = Send "GET" "/api/health" "" ""
    if ($health.Status -ne 200) {
        Result "API radi (/api/health)" $false "Nema odgovora sa $BaseUrl. Pokreni: dotnet run --project backend/Platform.Api --launch-profile Platform.Api"
    }
    else {
        $base = "/api/laboratories"
        $title = "LAB-03 demo " + (Get-Date -Format "HHmmss")

        # 1) nastavnik kursa kreira laboratoriju
        $created = Send "POST" "$base/" $teacher ('{"title":"' + $title + '","courseId":"' + $course + '"}')
        Expect "1. Nastavnik kreira laboratoriju na kursu" 201 $created.Status
        if ($created.Status -eq 401) {
            Write-Host "         Savet: API ne prepoznaje X-Test-User. Proveri da je pokrenut sa" -ForegroundColor Yellow
            Write-Host "         `$env:Laboratories__UseTestIdentity = `"true`" u Development rezimu (od PR #468)." -ForegroundColor Yellow
        }
        $id = if ($created.Status -eq 201) { ($created.Body | ConvertFrom-Json).id } else { "" }

        if (-not $id) {
            Result "Laboratorija za ostale korake" $false "Bez ID-a iz koraka 1 ostali koraci se preskacu."
        }
        else {
            Write-Host "         id = $id" -ForegroundColor DarkGray

            # 2) nastavnik otvara svoju laboratoriju (nacrt)
            Expect "2. Nastavnik otvara svoju laboratoriju" 200 (Send "GET" "$base/$id" $teacher "").Status

            # 3) nastavnik preimenuje svoju laboratoriju
            $renamedTitle = "$title (izmenjeno)"
            Expect "3. Nastavnik preimenuje svoju laboratoriju" 200 (Send "PATCH" "$base/$id/title" $teacher ('{"title":"' + $renamedTitle + '"}')).Status

            # 4) student kursa i nacrt
            Expect "4. Student kursa otvara nacrt" 404 (Send "GET" "$base/$id" $student "").Status

            # 5) korisnik van kursa: isti 404 i isto telo kao nepostojeca laboratorija
            $foreign = Send "GET" "$base/$id" $outsider ""
            $missing = Send "GET" "$base/00000000-0000-0000-0000-000000000001" $outsider ""
            Expect "5. Korisnik van kursa otvara laboratoriju" 404 $foreign.Status
            Result "5. Isto telo kao za nepostojecu laboratoriju" (($missing.Status -eq 404) -and ($foreign.Body -eq $missing.Body)) $foreign.Body

            # 6) bez identiteta
            Expect "6. Otvaranje bez identiteta" 401 (Send "GET" "$base/$id" "" "").Status

            # 7) nastavnik kursa koji nije autor ne menja naslov
            Expect "7. Nastavnik koji nije autor preimenuje" 404 (Send "PATCH" "$base/$id/title" $otherTeacher '{"title":"Tudja izmena"}').Status
            $after = Send "GET" "$base/$id" $teacher ""
            $kept = ($after.Status -eq 200) -and (($after.Body | ConvertFrom-Json).title -eq $renamedTitle)
            Result "7. Naslov posle odbijenog preimenovanja je isti" $kept "ocekivano '$renamedTitle'"

            # 8) nastavnik na kursu na kome nije nastavnik
            Expect "8. Nastavnik kreira na tudjem kursu" 403 (Send "POST" "$base/" $teacher ('{"title":"Tudji kurs","courseId":"' + $otherCourse + '"}')).Status

            Write-Host ""
            Write-Host "  Korak 9 (student kursa, objavljena laboratorija, 200) je u delu 1 (HTTP test)." -ForegroundColor DarkGray
            Write-Host "  U konzoli API-ja: 'Laboratory ... denied: ... reason=...' i, bez Audit baze," -ForegroundColor DarkGray
            Write-Host "  'Laboratory access audit not recorded ... status=Unavailable'." -ForegroundColor DarkGray
        }
    }
}

$client.Dispose()

# ------------------------------------------------------------------ zbir

Title "Zbir"
$failed = @($summary | Where-Object { -not $_.Passed })
Write-Host ("  Provera: {0}, uspesno: {1}, neuspesno: {2}" -f $summary.Count, ($summary.Count - $failed.Count), $failed.Count)
if ($failed.Count -gt 0) {
    $failed | ForEach-Object { Write-Host "  [FAIL] $($_.Check)" -ForegroundColor Red }
    exit 1
}
Write-Host "  LAB-03 demo PASS" -ForegroundColor Green
exit 0
