<img src="brand/logo.svg" alt="Logo van Conduit" height="72">

# Conduit

[English](README.md) · **Nederlands**

Remote connection manager voor Windows. Bewaar al je RDP-, SSH- en VNC-verbindingen in één versleuteld bestand, geordend in mappen, en open ze naast elkaar in tabbladen.

**[Download de nieuwste versie](https://github.com/rhisijmuiden/conduit/releases/latest)**: start `Conduit-prod-Setup.exe`, of gebruik `Conduit-prod-Portable.zip` zonder te installeren.

<picture>
  <source media="(prefers-color-scheme: light)" srcset="https://raw.githubusercontent.com/rhisijmuiden/conduit/screenshots/nl/light/sessions.png">
  <img alt="Conduit met links de mappen en rechts RDP-, VNC- en SSH-sessies in tabbladen" src="https://raw.githubusercontent.com/rhisijmuiden/conduit/screenshots/nl/dark/sessions.png">
</picture>

*Alle namen en adressen op de afbeeldingen zijn verzonnen. De afbeeldingen worden na elke release opnieuw uit de app gemaakt.*

## Wat kun je ermee

### Verbinden met RDP, SSH en VNC

- **RDP** met het Microsoft-onderdeel dat in Windows zit: volgt de grootte van het tabblad, volledig scherm, gedeeld klembord, lokale schijven en printers, beheersessie.
- **RD Gateway** met eigen credentials, los van de server erachter.
- **SSH** met een moderne terminal. Inloggen met een wachtwoord of een privésleutel. Kopiëren en plakken met de gewone sneltoetsen.
- **VNC** met alleen kijken, passend maken, gedeeld klembord en Ctrl+Alt+Del. Conduit laat zien of de verbinding versleuteld is.
- Alle sessies openen als tabbladen, door elkaar. Met **Ctrl+K** vind je een host op naam of adres.

### Groepen: alles wat bij elkaar hoort, één klik verderop

Zet een applicatieserver en de bijbehorende databaseserver in een groep. Dubbelklik op de groep en een balk onder de tabbladen toont de verbindingen: één klik verbindt of wisselt, en **Alles verbinden** opent ze samen. De tabbladen van een groep blijven naast elkaar staan. Een verbinding houdt haar plek in de mappen en mag in meer groepen zitten.

<picture>
  <source media="(prefers-color-scheme: light)" srcset="https://raw.githubusercontent.com/rhisijmuiden/conduit/screenshots/nl/light/groups.png">
  <img alt="De balk van de groep Webshop onder de tabbladen, met drie verbindingen" src="https://raw.githubusercontent.com/rhisijmuiden/conduit/screenshots/nl/dark/groups.png">
</picture>

### Credentials één keer instellen, op de map

Alles in een map gebruikt de credentials (inloggegevens) van die map. Een host kan ook eigen credentials hebben, andere kiezen uit de kluis, of er bij elke verbinding om vragen.

<picture>
  <source media="(prefers-color-scheme: light)" srcset="https://raw.githubusercontent.com/rhisijmuiden/conduit/screenshots/nl/light/credentials.png">
  <img alt="Credentials van een host: overnemen van de map, kiezen uit de kluis, vragen bij verbinden of alleen voor deze host" src="https://raw.githubusercontent.com/rhisijmuiden/conduit/screenshots/nl/dark/credentials.png">
</picture>

Bij de eigenschappen van een map zie je wat elke host erin overneemt, voor het inloggen en voor de RD Gateway.

<picture>
  <source media="(prefers-color-scheme: light)" srcset="https://raw.githubusercontent.com/rhisijmuiden/conduit/screenshots/nl/light/gateway.png">
  <img alt="Eigenschappen van een map met credentials uit de kluis en de RD Gateway" src="https://raw.githubusercontent.com/rhisijmuiden/conduit/screenshots/nl/dark/gateway.png">
</picture>

### Credentialkluis

Bewaar een account onder een naam en gebruik het op zoveel plekken als je wilt. Verandert een wachtwoord, dan pas je het op één plek aan.

<picture>
  <source media="(prefers-color-scheme: light)" srcset="https://raw.githubusercontent.com/rhisijmuiden/conduit/screenshots/nl/light/vault.png">
  <img alt="De credentialkluis met een lijst credentials en een bewerkvenster" src="https://raw.githubusercontent.com/rhisijmuiden/conduit/screenshots/nl/dark/vault.png">
</picture>

### Verbindingen delen zonder wachtwoorden te delen

**Exporteren zonder credentials** maakt een masterbestand voor een collega: mappen, hosts en groepen zitten erin, wachtwoorden en SSH-sleutels nooit. Je collega vult de eigen gegevens in. Notities gaan mee, tenzij je ze uitzet, dus zet daar geen wachtwoorden in.

<picture>
  <source media="(prefers-color-scheme: light)" srcset="https://raw.githubusercontent.com/rhisijmuiden/conduit/screenshots/nl/light/export.png">
  <img alt="Exportvenster dat laat zien wat er in het masterbestand komt en wat nooit" src="https://raw.githubusercontent.com/rhisijmuiden/conduit/screenshots/nl/dark/export.png">
</picture>

Is het masterbestand veranderd? Bij het bijwerken zie je eerst wat er verandert, met een waarschuwing als een opgeslagen wachtwoord naar een andere server zou gaan. Je eigen credentials blijven staan.

<picture>
  <source media="(prefers-color-scheme: light)" srcset="https://raw.githubusercontent.com/rhisijmuiden/conduit/screenshots/nl/light/update-overview.png">
  <img alt="Overzicht van de wijzigingen voordat je bijwerkt vanuit een masterbestand" src="https://raw.githubusercontent.com/rhisijmuiden/conduit/screenshots/nl/dark/update-overview.png">
</picture>

### Standaard veilig

- Het verbindingsbestand is versleuteld met AES-256-GCM. De sleutel komt via Argon2id uit je masterwachtwoord. Een vergeten masterwachtwoord kan niemand herstellen.
- Conduit vergrendelt zichzelf als Windows vergrendelt of in slaapstand gaat, en na 15 minuten zonder activiteit. Na het ontgrendelen zijn je open sessies er weer.
- Conduit onthoudt de SSH-hostsleutel en waarschuwt als die verandert.

<picture>
  <source media="(prefers-color-scheme: light)" srcset="https://raw.githubusercontent.com/rhisijmuiden/conduit/screenshots/nl/light/lock.png">
  <img alt="Vergrendelscherm dat om het masterwachtwoord vraagt" src="https://raw.githubusercontent.com/rhisijmuiden/conduit/screenshots/nl/dark/lock.png">
</picture>

### Naar je eigen smaak

Donker en licht thema, en Nederlands of Engels. Allebei wissel je in de titelbalk, zonder herstart.

<picture>
  <source media="(prefers-color-scheme: light)" srcset="https://raw.githubusercontent.com/rhisijmuiden/conduit/screenshots/nl/light/settings.png">
  <img alt="Instellingen met thema, taal, vergrendelen en updatekanaal" src="https://raw.githubusercontent.com/rhisijmuiden/conduit/screenshots/nl/dark/settings.png">
</picture>

### Bijwerken vanuit de app

De **Info**-knop toont je versie, zoekt naar een nieuwe en installeert die. Je kiest tussen het productiekanaal en het testkanaal, dat nieuwe versies als eerste krijgt.

<picture>
  <source media="(prefers-color-scheme: light)" srcset="https://raw.githubusercontent.com/rhisijmuiden/conduit/screenshots/nl/light/updates.png">
  <img alt="Infovenster met de versie, het updatekanaal en de controle op updates" src="https://raw.githubusercontent.com/rhisijmuiden/conduit/screenshots/nl/dark/updates.png">
</picture>

## Sneltoetsen

| Toetsen | Wat het doet |
|---|---|
| Ctrl+K | Een host zoeken en verbinden |
| Ctrl+Tab, Ctrl+Shift+Tab | Volgende of vorige sessie |
| Ctrl+W | De sessie sluiten |
| Ctrl+S | Het verbindingsbestand opslaan |
| Ctrl+L | Vergrendelen |

Zolang een VNC-scherm het toetsenbord heeft, gaan deze naar de computer op afstand, behalve Ctrl+Tab.

## Goed om te weten

- Conduit werkt op 64-bits Windows. SSH en VNC hebben ook de Microsoft Edge WebView2 Runtime nodig, die al in Windows 11 zit.
- Het installatieprogramma is nog niet ondertekend, dus Windows kan een SmartScreen-waarschuwing tonen.
- In ontwikkeling: een optionele [verbindingsserver](docs/SERVER.md) om mappen te delen met je team, met inloggen via Entra ID. Je kunt hem uitproberen, maar hij is nog niet klaar voor dagelijks gebruik.

## Voor ontwikkelaars

.NET 10 en WPF. `dotnet test Conduit.slnx` bouwt en test alles; de tests van de app zelf draaien alleen op Windows.

- [Plan](docs/PLAN.md), [technische afspraken](docs/CONTRACT.md), [huisstijl](brand/BRAND.md) (Engels)
- Branches: `main` = productie, `test` = testkanaal. Elke push naar een van beide maakt een release.
- De afbeeldingen komen uit [ScreenshotTests.cs](tests/Conduit.App.Tests/ScreenshotTests.cs).

## Licentie

Copyright (C) 2026 Reinder Halewijn. Conduit is open source onder de [GNU AGPL, alleen versie 3](LICENSE), met één [aanvullende toestemming](ADDITIONAL_PERMISSIONS.md) voor de Microsoft-onderdelen die nodig zijn. Je mag Conduit gebruiken, aanpassen en delen. Verspreid je een aangepaste versie of bied je die via een netwerk aan, dan moet je de broncode onder dezelfde licentie openbaar maken.
