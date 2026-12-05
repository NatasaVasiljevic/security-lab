<#
.SYNOPSIS
  ASN-05 demo: dodela za odredjenu grupu (druga grupa ne vidi privatnu dodelu).

.DESCRIPTION
  Pokrece AUTOMATSKE TESTOVE iz Platform.Tests po delovima i za svaku grupu ispisuje [OK] ili
  [FAIL]. Ovo nije zivi tok kroz API: u Development rezimu nema dodela, a van njega jos nema
  trajnog skladista dodela (vidi docs/components/ASN-05.md). API, baza i Docker nisu potrebni.

  Deo 7 koristi laznu autorizaciju i lazno skladiste pokusaja; provera grupe je prava.

  Deo 6 proverava da je van Development-a registrovan adapter ACC-06; citanje grupa iz baze
  je u tim testovima zamenjeno laznim citacem.

  Ugasi API pre pokretanja: pokrenut API zakljucava DLL-ove, pa build ne uspeva.

.EXAMPLE
  ./scripts/asn05-demo.ps1
#>
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
$testProject = Join-Path $root "backend/Platform.Tests"
$summary = New-Object 'System.Collections.Generic.List[object]'

function Title([string]$Text) {
    Write-Host ""
    Write-Host ("=" * 78) -ForegroundColor DarkCyan
    Write-Host "  $Text" -ForegroundColor Cyan
    Write-Host ("=" * 78) -ForegroundColor DarkCyan
}

function Result([string]$Name, [bool]$Ok, [string]$Detail) {
    $summary.Add([pscustomobject]@{ Check = $Name; Passed = $Ok })
    if ($Ok) { Write-Host "  [OK]   $Name" -ForegroundColor Green }
    else { Write-Host "  [FAIL] $Name" -ForegroundColor Red }
    if ($Detail) { Write-Host "         $Detail" -ForegroundColor DarkGray }
}

# Svaka klasa ili prefiks testova iz filtera pripada namespace-u Platform.Tests.Assignments.
function Run-Tests([string]$Name, [string[]]$Tests) {
    $filter = ($Tests | ForEach-Object { "FullyQualifiedName~Platform.Tests.Assignments.$_" }) -join "|"
    # Samo stdout: u Windows PowerShell 5.1 preusmeren stderr (2>&1) uz "Stop" prekida skript.
    $output = & dotnet test $testProject --no-build --nologo --verbosity quiet --filter $filter
    $line = $output | Select-String -Pattern "Passed!|Failed!|No test matches" | Select-Object -Last 1
    $detail = if ($line) { ($line.Line -replace '\s+-\s+Platform\.Tests.*$', '').Trim() } else { "nema rezultata testova" }
    $ok = ($LASTEXITCODE -eq 0) -and ($null -ne $line) -and ($line.Line -match "Passed!")
    Result $Name $ok $detail
}

Title "ASN-05: automatski testovi (backend/Platform.Tests)"
& dotnet build $testProject --nologo --verbosity quiet | Out-Null
if ($LASTEXITCODE -ne 0) {
    Result "Build Platform.Tests" $false "dotnet build nije uspeo; ugasi API ako radi, ili pokreni build rucno za detalje."
}
else {
    Run-Tests "1. Pravilo vidljivosti (AssignmentGroupPolicy)" @("AssignmentGroupPolicyTests")
    Run-Tests "2. Clanstvo u grupi: tacan kurs, grupa i student" @("InMemoryGroupMembershipTests")
    Run-Tests "3. Lista dodela: druga grupa ne vidi grupnu dodelu" @("VisibleAssignmentsServiceTests", "AssignmentsHttpTests.List_")
    Run-Tests "4. Otvaranje po ID-u: ista 404 za skrivenu i nepostojecu" @("AssignmentLookupServiceTests", "AssignmentsHttpTests.GetById_")
    Run-Tests "5. Sakrivene dodele: server log i audit" @("LoggingAssignmentVisibilityLogTests", "AuditAssignmentVisibilityLogTests")
    Run-Tests "6. Van Development-a: adapter ACC-06 za clanstvo u grupi" @("AssignmentGroupMembershipRegistrationTests")
    Run-Tests "7. Pokretanje pokusaja: druga grupa ne moze ni direktnim pozivom" @("StartAttemptServiceTests.StartAttempt_GroupAssignment", "AssignmentCommandsHttpTests.Start_GroupAssignment")
}

# ------------------------------------------------------------------ zbir

Title "Zbir"
$failed = @($summary | Where-Object { -not $_.Passed })
Write-Host ("  Provera: {0}, uspesno: {1}, neuspesno: {2}" -f $summary.Count, ($summary.Count - $failed.Count), $failed.Count)
if ($failed.Count -gt 0) {
    $failed | ForEach-Object { Write-Host "  [FAIL] $($_.Check)" -ForegroundColor Red }
    exit 1
}
Write-Host "  ASN-05 demo PASS" -ForegroundColor Green
exit 0
