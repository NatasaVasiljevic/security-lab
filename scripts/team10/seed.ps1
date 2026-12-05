# Tim 10 (ACC-02, ACC-07): upisuje probne podatke za demonstraciju u lokalnu bazu jednom komandom.
#
#   powershell -ExecutionPolicy Bypass -File scripts/team10/seed.ps1
#
# Ne pokrece backend i ne koristi dotnet: podatke upisuje direktno u bazu, iz fajla scripts/team10/seed.sql,
# preko psql-a u Docker kontejneru baze (servis db).
#
# 1. Proverava .env i Docker i ceka da baza bude spremna.
# 2. Proverava da postoje seme i probni nalozi (prave ih pokretanje projekta po uputstvu, ne ovaj seed).
# 3. Izvrsava seed.sql: kursevi Tima 21 (ako ih nema) i clanstva nastavnika i saradnika.
# 4. Proverava podatke u bazi i ispisuje ih.
#
# Ponovno pokretanje je bezbedno: postojeci zapisi se ne menjaju i nista se ne brise.
# Samo za lokalni razvoj; nikad je ne usmeravaj na deljenu ili produkcionu bazu.
[CmdletBinding()]
param(
    # Proverava preduslove i ne menja nista.
    [switch]$CheckOnly
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'common.ps1')
$root = Get-Team10Root
$t = $script:Team10

Push-Location $root
try {
    Write-Team10Step '1/4' 'Provera .env, Docker-a i baze...'
    $envValues = Read-Team10Env $root
    Assert-Team10Command 'docker' 'Instaliraj i pokreni Docker Desktop.'
    Initialize-Team10Compose
    Wait-Team10Database
    Write-Host '  Baza je spremna.' -ForegroundColor Green

    Write-Team10Step '2/4' 'Provera sema i probnih naloga (nista se ne menja)...'
    $missing = Get-Team10MissingPrerequisites $envValues
    if ($missing.Count -gt 0) {
        Write-Host '  Pre seed-a nedostaje:' -ForegroundColor Yellow
        $missing | ForEach-Object { Write-Host "  - $_" -ForegroundColor Yellow }
        throw 'Preduslovi nisu ispunjeni. Koraci su u docs/components/ACC-02-ACC-07-pokretanje.md (koraci 2-6).'
    }
    Write-Host '  Seme i probni nalozi postoje.' -ForegroundColor Green
    if (-not (Test-Team10AuditRuntimeRole $envValues)) {
        Write-Host '  Napomena: nema Audit uloge za prijavu; pre demonstracije pokreni scripts/audit/bootstrap-runtime.ps1.' -ForegroundColor Yellow
    }
    if ($CheckOnly) {
        Write-Host 'Team 10 seed CHECK PASS: nista nije promenjeno (-CheckOnly).'
        return
    }

    Write-Team10Step '3/4' 'Upis podataka (scripts/team10/seed.sql)...'
    Invoke-Team10PsqlFile $envValues (Join-Path $PSScriptRoot 'seed.sql')
    Write-Host '  Gotovo.' -ForegroundColor Green

    Write-Team10Step '4/4' 'Provera podataka u bazi...'
    $accounts = @(Invoke-Team10Psql $envValues @"
SELECT email, role, status FROM identity.accounts
WHERE id IN ('$($t.Admin)', '$($t.Student)', '$($t.Teacher)', '$($t.Blocked)') ORDER BY email;
"@)
    $courses = @(Invoke-Team10Psql $envValues @"
SELECT "Code", "Id", "Status" FROM courses."Courses"
WHERE "Id" IN ('$($t.OibCourse)', '$($t.WebCourse)', '$($t.ArchivedCourse)') AND NOT "IsDeleted" ORDER BY "Code";
"@)
    $members = @(Invoke-Team10Psql $envValues @"
SELECT c."Code", a.email, m."Role" FROM membership."CourseMembers" m
JOIN courses."Courses" c ON c."Id" = m."CourseId"
LEFT JOIN identity.accounts a ON a.id = m."AccountId"
WHERE m."Status" = 'Active' AND m."CourseId" IN ('$($t.OibCourse)', '$($t.WebCourse)')
ORDER BY c."Code", a.email;
"@)

    Write-Host '  Nalozi (email | uloga | status):'
    $accounts | ForEach-Object { Write-Host "    $_" }
    Write-Host '  Kursevi (sifra | id | status):'
    $courses | ForEach-Object { Write-Host "    $_" }
    Write-Host '  Aktivna clanstva (kurs | nalog | uloga):'
    $members | ForEach-Object { Write-Host "    $_" }

    if ($courses.Count -lt 3) { throw "Ocekivana 3 kursa (OIB-2026, WEB-2026, OIB-2025), pronadjeno $($courses.Count)." }
    $count = Get-Team10MembershipCount $envValues
    if ($count -lt 3) {
        throw "Ocekivana 3 clanstva (nastavnik na OIB-2026 i WEB-2026, saradnik na WEB-2026), pronadjeno $count. Neki nalog verovatno vec ima drugu aktivnu ulogu u tom kursu; seed je ne menja (vidi Poznata ogranicenja u uputstvu)."
    }

    Write-Host ''
    Write-Host 'Team 10 seed PASS: kursevi i clanstva za ACC-02 i ACC-07 su u bazi.' -ForegroundColor Green
    Write-Host 'Demonstracija: powershell -ExecutionPolicy Bypass -File scripts/team10/demo.ps1'
}
finally {
    Pop-Location
}
