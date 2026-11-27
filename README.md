# CaptureView

Een simpel Windows-programma dat het beeld en geluid van je USB3-capture-kaart
("C1-1 USB3 Video" + "C1-1 USB3 Audio") toont in een venster zonder randen.
Dat venster deel je in Discord via **Go Live**. Openen is meteen beeld: geen scènes, geen bronnen.

## Installeren

Rechtsklik op `install.ps1` → **Uitvoeren met PowerShell**, of in PowerShell:

```powershell
powershell -ExecutionPolicy Bypass -File .\install.ps1
```

Dat zet CaptureView in `%LOCALAPPDATA%\Programs\CaptureView` (geen beheerdersrechten nodig) en maakt een
snelkoppeling in het **Startmenu** en op het **bureaublad**. Na een nieuwe build opnieuw draaien = bijwerken.
Verwijderen: `.\install.ps1 -Uninstall` (je instellingen blijven bewaard).

Zonder installeren kan ook: `publish\CaptureView.exe` is één los bestand dat je overal neer kunt zetten.

## Bijwerken

CaptureView kijkt bij het starten of er op GitHub een nieuwere versie staat
([Releases](https://github.com/kevintjuh1-boop/CaptureView/releases)). Is die er, dan verschijnt
**Update x.y.z · U** in de statusbalk en een knop **Bijwerken** in het paneel (Tab). Druk op **U** of klik
op de knop: de nieuwe exe wordt gedownload, gecontroleerd (grootte + SHA-256), omgewisseld en CaptureView
start opnieuw. Je instellingen blijven staan. Uitzetten: `"CheckForUpdates": false` in `settings.json`.

Een nieuwe versie uitbrengen (vereist een ingelogde `gh`):

```powershell
.\release.ps1 -Version 1.1.0 -Notes "Wat er nieuw is"
```

## Starten

Start CaptureView via het Startmenu of de snelkoppeling op je bureaublad.

- Het programma zoekt de kaart zelf en kiest automatisch de beste stand.
- Het geluid van de kaart speelt in CaptureView zelf af, zodat Discord het oppikt
  als je het venster deelt.
- Valt de kaart weg (kabel eruit, OBS die hem bezet houdt), dan probeert CaptureView het
  elke seconde opnieuw.

## Delen in Discord

1. Start CaptureView.
2. In Discord: **Go Live** (schermpje-icoon), kies het venster **CaptureView**,
   kwaliteit **1080p, 60 fps**, en zet **Geluid** aan.
3. Druk op **F11** (volledig scherm) of **1** (ware grootte). Discord streamt het venster
   op het formaat waarop het op je scherm staat; een klein venster wordt dus een kleine stream.

De statusbalk en het instellingenpaneel zijn aparte vensters. Je vrienden zien ze daardoor niet
als je alleen het CaptureView-venster deelt.

## Sneltoetsen

| Toets | Wat |
|---|---|
| F11, F, Enter, dubbelklik | Volledig scherm aan/uit |
| M | Geluid aan/uit |
| S of F1 | Statusbalk tonen/verbergen |
| Tab, I, rechtermuisknop | Instellingenpaneel |
| 1 | Venster op ware grootte (1920 × 1080) |
| Esc | Paneel sluiten / volledig scherm uit |
| Ctrl+R | Opnieuw verbinden |
| U | Update installeren (als die er is) |
| Ctrl+W / Ctrl+Q | Afsluiten |

Slepen kan overal in het venster, en vergroten of verkleinen kan aan de randen
(de beeldverhouding blijft behouden).

## "Automatisch": welke stand?

Deze kaart schaalt zelf en biedt ruim 200 standen aan, waaronder onbruikbare
(1920 × 2160, 4K op 18 fps). Een UVC-kaart vertelt niet wat er via HDMI binnenkomt.
"Automatisch" kiest daarom de hoogste **16:9-stand tot en met 1080p op ≥ 50 fps**, en
daarbinnen bij voorkeur ongecomprimeerd (NV12 > YUY2 > MJPEG). Bij deze kaart is dat
**1920 × 1080, 60 fps, NV12**. Dat is ook precies het maximum van Discord Go Live.
Andere standen kies je met de hand in het paneel (Tab).

## Hoe het snel blijft

- Media Foundation in lage-vertragingsstand, asynchroon: elk frame gaat direct door, zonder wachtrij.
- Het frame gaat meteen naar de GPU (RTX 2080). Kleurconversie en schalen doet de
  video-processor van de videokaart, waarna het frame direct wordt getoond
  (flip-model swapchain, maximaal 1 frame vooruit).
- Het geluid loopt via WASAPI met een korte buffer (~25 ms + 20 ms uitvoer). Klokverschil
  tussen kaart en geluidskaart wordt bijgesnoeid, zodat het geluid niet langzaam achter gaat lopen.
- Loopt het geluid vóór op het beeld? Zet in het paneel **Geluid vertragen** een paar tientallen ms hoger.

## Problemen

- **"Kaart bezet"**: een ander programma (meestal OBS) gebruikt de kaart. Sluit dat, dan
  verbindt CaptureView vanzelf.
- Logbestand: `%APPDATA%\CaptureView\capture.log` (gekozen stand, fps, geluidsformaat, fouten).
- Instellingen: `%APPDATA%\CaptureView\settings.json`.

## Bouwen

Vereist de .NET 10 SDK.

```powershell
dotnet publish src -c Release -o publish
```

Dat maakt één `publish\CaptureView.exe` (self-contained, ongeveer 50 MB).
