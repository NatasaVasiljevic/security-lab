# Projektna komponenta: IDN-05 / REV-05 — korisnički interfejs

**Tim:** 4

**Student:** Daniel Radovanovic,PR8/2023

**Zahtevi iz specifikacije:** IDN-05 (ograničenje broja pokušaja prijave), REV-05 (dvostepeno odobrenje objave); povezano: REV-01, REV-02, AUD-02

## Odgovornosti i granice

- **Procesi i korisnički scenariji:**
  - Korisnik se prijavljuje. Posle previše pokušaja server vraća `429` + `Retry-After`, a forma za prijavu prikazuje poruku „pokušajte kasnije" sa odbrojavanjem i blokira slanje do isteka (IDN-05).
  - Autor predaje reviziju na pregled (*Predaj*).
  - Recenzent vidi listu revizija na čekanju i otvara stranicu izmene (`/revisions/:revisionId`, može i direktnim linkom). Na njoj je panel za odluku odmah otvoren: jedno polje za obrazloženje i dugmad *Odobri i objavi* i *Vrati na doradu*, pa se odluka donosi na istoj stranici, bez prelaska na drugi ekran (REV-05). Vraćanje je jedan klik; objava je nepovratna (dodeljuje broj revizije), pa traži kratku potvrdu na istoj stranici („Potvrdi objavu" / „Odustani") koja pokazuje obrazloženje koje ide uz odobrenje.
  - Autor i recenzent vide istoriju odluka, najnoviju prvu: **ko** (email; trenutni korisnik je označen sa „(vi)"), **kada**, **zašto** (obrazloženje; obavezno kod vraćanja, opciono kod odobrenja, a kad ga nema piše „Bez obrazloženja."), nad kojim hešom sadržaja i sa kojim brojem revizije (REV-01, AUD-02).
- **Ugovori sa drugim modulima:**
  - `POST /api/auth/login` (`AuthController`, ACC-05) i odgovor `429` + `Retry-After` iz `IdentityRateLimitingExtensions` (IDN-05). Sesija je HttpOnly kolačić; UI nikad ne vidi token.
  - REV-05 HTTP API: [`REV-05-use-cases-api.md`](REV-05-use-cases-api.md) (Marko). Rute: `GET /api/revisions/pending-reviews`, `GET /api/revisions/mine`, `GET /api/revisions/{id}`, `POST /api/revisions/{id}/submit|approve|return`.
  - UI ne odlučuje o pravima. Dugmad se prikazuju prema `allowedActions` koje vraća server, a server svaku radnju ponovo proverava (`IAccessDecision`, Luka).
- **Status implementacije:**
  - Urađeno i pokriveno testovima: poruka „pokušajte kasnije" u formi za prijavu (`components/LoginForm.tsx`), lista na čekanju, „moje revizije", detalj revizije sa radnjama, istorija odluka.
  - Usklađeno sa pravim REV-05 API-jem: poruke za sve kodove grešaka koje API vraća, sesija preko kolačića.
  - Stranica izmene i istorija odluka (2026-12): obrazloženje se šalje uz vraćanje (obavezno) i uz odobrenje (opciono), nikad uz predaju. **Zavisi od backend izmene (Marko):** `ReviewCommand.Parse` mora da prihvati opciono obrazloženje uz `approve`, a istorija mora da vraća email aktera u `displayName`. Dok to nije spojeno, UI umesto ID-a prikazuje skraćeni ID („korisnik 44444444…"), a odobrenje sa obrazloženjem server odbija sa `400 invalid_input`.
  - Stari zaseban ekran za prijavu (`pages/LoginPage.tsx`, `api/auth.ts`) je uklonjen; ponašanje za `429` je prebačeno u aktivnu formu `components/LoginForm.tsx`, koju koriste rute `/login` i početna strana.
  - Dev mock (`npm run dev:mock`, `api/mock.ts`) ostaje kao alat za lokalni razvoj; koristi ga i LAB demo (`handleLabMock`). Pravila za revizije u mocku prate pravi API (npr. komentar samo uz vraćanje). Mock ne ulazi u produkcioni build.

## Arhitektura komponente

```mermaid
flowchart LR
  subgraph Browser [Browser - nepouzdana zona]
    LF[components/LoginForm] --> AC[auth/AuthContext + apiClient]
    LF --> CD[hooks/useCountdown + parseRetryAfter]
    RL[pages/RevisionListPage] --> REV[api/revisions.ts]
    RD[pages/RevisionDetailPage] --> REV
    RD --> DH[components/RevisionBits]
    REV --> HTTP[api/http.ts<br/>greške, Idempotency-Key, kolačić]
  end
  AC -->|HTTPS, HttpOnly kolačić| API[Platform.Api]
  HTTP -->|HTTPS, HttpOnly kolačić| API
  API --> LOGIN[AuthController + rate limiter IDN-05]
  API --> REVAPI[REV-05 endpointi]
  REVAPI --> ACC[[IAccessDecision]]
  REVAPI --> DB[(Laboratories DB: revizije, odluke)]
  REVAPI --> AUD[[Audit AUD-01/02]]
```

Unutar `frontend/src`: `api/` (komunikacija sa REV-05 API-jem, bez React-a), `pages/` (ekrani revizija), `components/` (forma za prijavu, prikaz statusa i istorije), `hooks/` (odbrojavanje).

## Dijagram toka podataka

```mermaid
flowchart LR
  U[Korisnik] -->|email, lozinka| P1((Forma za prijavu))
  P1 -->|POST /api/auth/login| S1[Server: ACC-05 + IDN-05]
  S1 -->|200 + Set-Cookie / 401 generička poruka / 429 + Retry-After| P1
  S1 -->|HttpOnly kolačić sesije| C[(Kolačić u browseru)]

  R[Recenzent / autor] -->|izbor revizije, obrazloženje odluke| P2((Stranica izmene<br/>/revisions/:id))
  C --> P2
  P2 -->|GET pending-reviews, mine, revizija| S2[Server: REV-05]
  P2 -->|POST submit / approve / return<br/>rowVersion, contentHash, Idempotency-Key,<br/>obrazloženje: obavezno uz return, opciono uz approve| S2
  S2 -->|odluka: akter, vreme, obrazloženje, heš, broj revizije| D[(Baza: revizije i odluke)]
  D -->|istorija odluka| S2
  S2 -->|RevisionDetail, allowedActions,<br/>istorija: ko - email, kada, zašto<br/>ili 400 / 403 / 404 / 409 / 422 / 503| P2
  S2 -->|zapis bez tajni i bez obrazloženja| A[(Audit log)]
```

Granica poverenja je između browsera i `Platform.Api`. Sve levo od servera smatra se nepouzdanim: provere u UI-ju (blokada dugmeta, prazan komentar) služe samo za korisničko iskustvo i ne zamenjuju serverske.

## Bezbednosni zahtevi

- **Serverske provere pristupa:**
  - UI ne zaključuje sam ko sme šta. Koristi samo `allowedActions` sa servera, a server svaku komandu ponovo autorizuje (spec. 2.1).
  - Za tuđu reviziju server vraća `404`, pa UI prikazuje istu poruku za „ne postoji" i „nemate pristup".
  - Autor koji pokuša da odobri svoju reviziju dobija `403 self_approval_forbidden` (REV-05), i UI to jasno prikazuje.
- **Validacija ulaza i osetljivi podaci:**
  - Sesija je HttpOnly kolačić (ACC-05), pa JavaScript (i eventualni XSS) ne može da pročita token. Browser ga sam šalje uz zahteve na isti origin; UI ne čuva nikakav token. (`session` u `api/http.ts` služi samo dev mocku.)
  - Za pogrešne podatke i zaključan nalog uvek se prikazuje ista generička poruka, bez otkrivanja da li nalog postoji (IDN-05).
  - Komentari i ostali tekst sa servera prikazuju se kao običan tekst (React escaping), nikad kao HTML.
  - ID revizije se enkoduje u URL-u (`encodeURIComponent`), pa nema path traversal-a kroz ID.
  - `Retry-After` se parsira strogo (sekunde ili HTTP datum) i ograničen je na najviše 1 h. Bez headera čeka se 60 s.
  - Svaka komanda šalje `rowVersion` i `contentHash` koje je korisnik video, pa server odbija odobrenje sadržaja koji se u međuvremenu promenio (TOCTOU, `409`).
  - Obrazloženje je obavezno uz vraćanje, opciono uz odobrenje i nikad se ne šalje uz predaju; prazno obrazloženje se ne šalje. Ograničenje je 1000 znakova, i u UI-ju i na serveru.
  - Izmena obrazloženja posle mrežne greške je nova namera i dobija nov `Idempotency-Key`, pa server ne vraća `idempotency_key_reused`.
  - `Idempotency-Key` se zadržava posle mrežne greške, pa ponovni pokušaj ne pravi dve odluke.
- **Negativni scenariji (pokriveni testovima):**
  - `429` blokira formu za prijavu i ne šalje nove zahteve do isteka; posle isteka forma ponovo radi.
  - Neispravan ili nedostajući `Retry-After` (`abc`, `-5`, `1.5`, ogromna vrednost, bez headera) daje bezbednu vrednost.
  - Vraćanje bez obrazloženja ili samo sa razmacima se ne šalje; predugačko obrazloženje blokira obe odluke; uz predaju se obrazloženje ne šalje.
  - Stranica `/revisions/:revisionId` traži prijavu i bez sesije ne učitava reviziju.
  - Odobrenje ne šalje zahtev pre potvrde; izmena obrazloženja poništava započetu potvrdu, pa se tekst namenjen vraćanju ne objavi greškom.
  - `403`, `404`, `409` (sa osvežavanjem), `422` (sa listom grešaka), greške samo sa `code` (npr. `policy_missing`) i mrežna greška prikazuju razumljivu poruku i ne ruše stranicu.
  - Komentar `<img src=x onerror=...>` se prikazuje kao tekst i ne pravi HTML element.

## Mapiranje kriterijuma prihvatanja

| Zahtev | Minimalni kriterijum | Gde je testirano |
| --- | --- | --- |
| IDN-05 | Prekomerni neuspešni pokušaji aktiviraju usporavanje/blokadu | `http.test.ts` (parsiranje `Retry-After`), `LoginForm.test.tsx` (poruka, odbrojavanje, blokada, odgovor kao iz pravog limitera). Samu blokadu sprovode server (limiter po IP-u) i zaključavanje naloga; zaključan nalog namerno dobija istu generičku poruku kao pogrešna lozinka. |
| REV-05 | Autor ne može sam da odobri reviziju ako je politika to zahtevala | `revisions.test.tsx` (prikaz `self_approval_forbidden`, dugmad prema `allowedActions`), `mock.test.ts`; serverska strana u Markovim testovima |
| REV-02 | Neispravan tip ili nepotpun evaluator blokira objavu | `revisions.test.tsx` (prikaz grešaka za `422`) |
| AUD-02 | Vidljiv je autor promene i ID objavljene verzije | `revisions.test.tsx` (`DecisionHistory`: ko, kada, obrazloženje, broj revizije, „(vi)") |
| REV-05 (korisnička priča) | Nastavnik odobrava ili vraća direktno sa stranice izmene, bez dodatnih koraka | `revisions.test.tsx` (panel odmah otvoren, vraćanje jednim klikom, potvrda objave: bez zahteva pre potvrde, tačno jedan posle, isti `Idempotency-Key` pri ponavljanju), `RevisionRouting.test.tsx` (direktan link, povratak na listu, zaštićena ruta) |

## Dokaz o radu

- **Grane:** `feature/REV-05-IDN-05-ui` (prvi PR, spojen), `feature/IDN-05-REV-05-login-429` (poruka za `429` u aktivnoj formi i usklađivanje sa pravim API-jem, spojen), `feature/REV-05-stranica-izmene-istorija` (stranica izmene i istorija odluka).
- **Fajlovi:** `frontend/src/components/LoginForm.tsx` (poruka za `429`), `frontend/src/api/{http,revisions,mock}.ts`, `frontend/src/pages/Revision*.tsx`, `frontend/src/components/RevisionBits.tsx`, `frontend/src/hooks/useCountdown.ts`, `frontend/src/__tests__/{LoginForm.test.tsx,revisions.test.tsx,RevisionRouting.test.tsx,http.test.ts,mock.test.ts}`, `frontend/src/App.tsx` (sekcija revizija i ruta `/revisions/:revisionId`), `frontend/README.md`, ovaj dokument.
- **Pokretanje:** `cd frontend && npm ci && npm test` (testovi), `npm run dev` uz pokrenut backend (vidi `docs/DEVELOPMENT.md`), `npm run dev:mock` bez backenda.
- **Testovi i rezultati:** 2026-12-03 / 709 passed (58 fajlova, ceo frontend; od toga IDN-05/REV-05 UI: `LoginForm.test.tsx`, `revisions.test.tsx`, `RevisionRouting.test.tsx`, `http.test.ts`, `mock.test.ts`).
- **Integracija sa backendom:** `/api/auth/login` ima `[EnableRateLimiting(RateLimitPolicies.Login)]`, a odbijanje vraća `429`, `Retry-After` u sekundama i `{ code: "rate_limited" }`; `LoginForm.test.tsx` koristi isti oblik odgovora.
- **Sledeći koraci:** backend izmena za opciono obrazloženje uz odobrenje i email aktera u istoriji (Marko); zajednička ručna demonstracija kompletnog toka sa backendom i bazom.