# Via.Commander

Dvojpanelový správca súborov pre Windows (náhrada Total Commandera pre interné prostredie).
Samostatný program – po zostavení je to jeden `ViaCommander.exe`, netreba inštalovať .NET ani práva správcu.

## Funkcie

- Dva panely, záložky (Ctrl+T / Ctrl+W), zoradenie (Ctrl+F3–F6), rýchle hľadanie písaním, označovanie (Insert, Space, `+`, `-`, `*`, pravé tlačidlo)
- Funkčné klávesy ako v Total Commanderi: **F2** obnoviť, **F3** zobraziť, **F4** upraviť, **F5** kopírovať, **F6** presunúť/premenovať, **F7** nový priečinok, **F8** zmazať, **Shift+F6** premenovať, **Shift+F4** nový súbor, **Alt+F7** hľadať, **Alt+F5** zbaliť do ZIP, **Alt+F9** rozbaliť
- Archívy otvorené ako priečinky: ZIP (čítanie aj zápis), 7z, RAR, TAR, TAR.GZ/BZ2/XZ (čítanie)
- FTP, FTPS, SFTP: pripojenia cez **Ctrl+F** alebo priamo adresa do riadka cesty (`sftp://pouzivatel@server:22/cesta`)
- Kopírovanie/presun medzi čímkoľvek (disk ↔ archív ↔ server) cez frontu na pozadí, s riešením konfliktov, opakovaním pri chybe, kontrolou veľkosti alebo SHA-256 a upratovaním nedokončených súborov
- Hľadanie podľa masky, textu vo vnútri, aj v archívoch; porovnanie priečinkov; výpočet veľkosti priečinkov
- Vstavané zobrazenie (text, hex, obrázky) a jednoduchý editor

## Bezpečnosť

- Žiadna telemetria, pri štarte sa nepripája nikam
- Heslá sa ukladajú iba šifrovane cez Windows DPAPI (viazané na používateľa); inak sa len pýtajú a držia v pamäti
- SFTP: odtlačok kľúča servera, FTPS: odtlačok certifikátu – pri prvom pripojení aj pri zmene sa pýta na súhlas
- Nešifrované FTP vyžaduje potvrdenie; FTPS používa TLS 1.2
- Mazanie ide predvolene do koša; program beží bez práv správcu
- Prenosný režim: ak je vedľa `ViaCommander.exe` súbor `portable.flag`, nastavenia sú v podpriečinku `data`
- Nastavenia: `%APPDATA%\ViaCommander` (`settings.json`, `connections.json`, `trusted-hosts.json`, `error.log`)

## Zostavenie

```powershell
dotnet test tests/ViaCommander.Core.Tests
.\publish.ps1            # vytvorí dist\win-x64\ViaCommander.exe
```

Zdrojové kódy: `src/ViaCommander.Core` (súborový systém, operácie, FTP/SFTP, vyhľadávanie – bez závislosti na Windows),
`src/ViaCommander.App` (WPF okno), `tests/ViaCommander.Core.Tests` (98 testov, vrátane skutočných FTP/FTPS/SFTP serverov).

## Stav

Verzia 0.1. Jadro je pokryté automatickými testami. Okno (WPF) sa dá zostaviť, ale prvé nasadenie treba vyskúšať na Windows
(vzhľad, klávesy, ikony). Svetlá téma; tmavá zatiaľ nie je.

## Verzia 0.2 – vzhľad

- Dva štýly okna (Via.Commander, Microsoft 365) a téma svetlá / tmavá / podľa systému (Zobraziť alebo Nastavenie).
- Väčšie predvolené písmo (14 px), zmena cez Ctrl+ / Ctrl−.
- Nová lišta diskov, okno „O programe“ (autor VIAIMAGIA.COM, vývoj Claude AI – Anthropic, Buy me a coffee + QR).
- Používateľská príručka (HTML so snímkami) v menu Pomoc, kláves F1.
- Aplikácia je teraz na .NET 10 (kvôli vstavanej tmavej téme WPF); jadro zostáva na .NET 8.
- FTP(S) používa TLS 1.2 (stabilný prenos pri ukončení spojenia).
- Adresa „Buy me a coffee“: https://buymeacoffee.com/viaimagia.com (`Dialogs/AboutWindow.cs`, konštanta `CoffeeUrl`).

## Verzia 0.3 – automatické aktualizácie

- Program po štarte (o 60 s) a každé 4 h skontroluje `latest.json` na GitHub Release so značkou `latest-build` (variant A: verejný repozitár). Súbor sa stiahne na pozadí, overí sa SHA-256 a v okne sa ukáže „Nainštalovať a reštartovať“.
- Ručne: Pomoc → Skontrolovať aktualizácie. Vypnutie: Nastavenie → Automaticky hľadať aktualizácie.
- CI: `.github/workflows/release.yml` pri každom pushi na `main` otestuje, zostaví a zverejní vydanie. Verzia sa berie z `Directory.Build.props`; **pri každom vydaní ju treba zvýšiť**, program porovnáva čísla verzií.
- Adresa vydaní je v `UpdateService.DefaultFeed` (Core/Updates).
- Výmena exe: pomocný skript počká na ukončenie programu, prekopíruje súbor a spustí ho znova. Vyžaduje právo zápisu do priečinka programu.

## Verzia 0.4 – úvodná obrazovka

- Úvodná obrazovka (návrh C): zobrazí sa pri prvom štarte v daný deň a po zmene verzie; zavrie sa sama alebo kliknutím/klávesom. Vypnutie: Nastavenie → Úvodná obrazovka.

### 0.4.1
- Oprava: po zatvorení úvodnej obrazovky sa program ukončil (úvodné okno sa považovalo za hlavné).

### 0.4.2
- Oprava: pri úprave cesty (kliknutie do poľa nad panelom) bol text neviditeľný (biely na bielom); teraz je v farbe témy.
