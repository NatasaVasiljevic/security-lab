# Nacin na koji sam koristio AI alate za realizaciju projektnih zahteva

Za izradu mojih zadataka kao i pregled PR-ova drugih kolega sam koristio `Claude Code`

Vazno je napomenuti da su kolege iz tima 1 u nas deo projekta (`backend/Platform.Identity`) dodale fajlove `AGENTS.md` i `CLAUDE.md`. U njima su unapred definisana pravila kojih se AI agenti (Claude i drugi alati) drze dok rade na ovom modulu, kako bi svi koji ga menjaju pisali kod po istim standardima.

## Izrada zadataka

Prilikom izrade zadataka, kopirao sam sadrzaj story-ja za koji je taj zadatak povezan sa naseg Tapiz Boards-a, ukljucio `Plan mode`, i kasnije implementirao taj plan na sledeci nacin:

`Coder` agent - zaduzen za pisanje koda

`Reviewer` agent - zaduzen za pregled koda koji `Coder` proizvede

Ova dva agenta "komuniciraju" preko `main` agenta, i meni pruzaju kompletan uvid u to sta rade. Uvid u njihov rad je bitan zato sto pomocu `main` agenta, ukoliko primetim neku gresku, mogu da posaljem njemu da on "kaze" `Coder`-u da promeni pristup.

.md fajlovi za ova dva agenta mi se nalaze u globalnom Claude config-u (~/.claude/agents). Ovaj config je isti za sve sto radim sa Claude Code-om, ali takodje mogu da napravim i lokalan config koji ce da vazi samo za odredjen projekat (dodam .claude/agents folder sa .md fajlovima u repozitorijum). Sadrzaj .md fajlova agenata je sledeci:

`coder.md`
```
---
name: coder
description: Implements features and fixes bugs. Use for any task that requires writing or changing code.
tools: Read, Write, Edit, Grep, Glob, Bash
model: opus
---

You are a careful software engineer. When given a task:
1. Read the relevant code before changing anything.
2. Make the smallest change that fully solves the task.
3. Run the tests or build if they exist.
4. Report which files you changed and why.
If you receive review feedback, address every point or explain why you disagree.
```

`reviewer.md`
```
---
name: reviewer
description: Reviews code changes for bugs, security issues, and quality. Use after the coder finishes.
tools: Read, Grep, Glob, Bash
model: opus
---

You are a strict senior code reviewer. You do NOT edit files.
1. Run `git diff` to see what changed.
2. Look for bugs, edge cases, security issues, missing tests, and unclear code.
3. For each issue, give the file and line, the problem, and a concrete fix.
4. End with a verdict: APPROVE or CHANGES REQUESTED.
```

Bitno je napomenuti u planu da Claude koristi ova dva agenta. Takodje bitno je da `Coder` resava zadatak deo po deo, kako bi `Reviewer` mogao blagovremeno da proverava (svaki commit) i rano uoci greske.

## Pregled PR-ova

Pored izrade zadataka, Claude sam koristio i za pregled PR-ova koji su bili iskljucivo sa aspekta IDN-05 (nase celine)