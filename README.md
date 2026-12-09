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

## Andere kaart of geluidsbron kiezen (bijv. Elgato)

Open het paneel (**Tab**). Bovenaan de linkerkolom staan keuzelijsten, net als een bron in OBS:

- **Videobron** (onder *Beeldstand*): elke videobron die Windows kent, bijvoorbeeld *Game Capture HD60 X* of *Cam Link 4K*.
- **Ingang** (onder *Geluid*): elk opnameapparaat van Windows, dus ook het geluid van een Elgato, een losse
  geluidskaart of een microfoon.
- **Afspelen via**: het apparaat waarop CaptureView het geluid afspeelt (standaard: wat Windows als standaard heeft).

**Automatisch** zoekt zelf naar iets dat op een capture-kaart lijkt (C1-1, Elgato, AVerMedia, …).
Je keuze wordt bewaard; is het apparaat er een keer niet, dan staat er *niet gevonden* en valt CaptureView terug op automatisch.
Onderaan de geluidslijsten opent **Geluidsinstellingen van Windows…** het bekende Geluid-venster.

## Delen in Discord

1. Start CaptureView.
2. In Discord: **Go Live** (schermpje-icoon), kies het venster **CaptureView**,
   kwaliteit **1080p, 60 fps**, en zet **Geluid** aan.
3. Druk op **F11** (volledig scherm) of **1** (ware grootte). Discord streamt het venster
   op het formaat waarop het op je scherm staat; een klein venster wordt dus een kleine stream.

De statusbalk en het instellingenpaneel zijn aparte vensters. Je vrienden zien ze daardoor niet
als je alleen het CaptureView-venster deelt.

## Nog een keer

Iets moois gebeurd? Druk op **R** (of **Ctrl+Alt+R**, dat werkt ook als een ander venster de focus heeft,
bijvoorbeeld Discord). De laatste 10 seconden spelen dan vertraagd (0,5×) af in het CaptureView-venster
zelf, dus je vrienden in de stream zien het ook. Er schuiven zwarte filmbalken in beeld met
**"Nog een keer."**, een dun lijntje laat zien hoe ver de herhaling is, en het geluid speelt vertraagd mee
(live geluid gaat zolang zacht uit). Na afloop vervaagt het beeld terug naar live en verschijnt kort
**LIVE** linksboven. Nog een keer op R drukken tijdens de herhaling = meteen terug naar live.

Hoe: CaptureView houdt de laatste ~20 s in het geheugen bij, gecodeerd door de videokaart zelf (NVENC,
H.264, ~16 Mbit/s, ongeveer 40 MB). Het live beeld merkt daar niets van: de encoder krijgt een kopie op
de GPU en het tonen wacht nergens op. Alleen tijdens een herhaling wordt er gedecodeerd en getekend.
Uitzetten: `"ReplayEnabled": false` in `settings.json` (snelheid: `ReplaySpeed`, lengte: `ReplaySeconds`).

## Hoogtepunten

CaptureView luistert mee naar het spelgeluid. Alleen een korte, steile knal die duidelijk boven het
geluid van de laatste ~45 seconden uitkomt (een explosie, een goal, gejuich) wordt een **moment**.
Aanhoudend lawaai (muziek, menu's) telt niet, net als zachte pieken en de overgang van stilte naar
geluid. Tussen twee automatische momenten zit minstens een minuut, en er komen er maximaal 6 per uur
(`HighlightMaxPerHour` in `settings.json`). Elke kandidaat staat met zijn waarden (piek, basis, stijging)
in `capture.log` als "hoogtepunt:" of "hoogtepunt afgewezen: reden", zodat je de gevoeligheid kunt
afstellen. Bij een moment komen 10 s ervoor en 5 s erna komen als mp4 in
`Video's\CaptureView\<datum tijd>\`. Rechtsboven verschijnt kort **Moment bewaard**; dat is een apart
venster, dus je vrienden in de stream zien het niet. Zelf markeren kan met **B** (of **Ctrl+Alt+B**,
ook als een ander venster de focus heeft).

In het paneel (Tab) onder **Hoogtepunten**: automatisch bewaren aan/uit, de gevoeligheid (1 = alleen de
allergrootste knallen, 10 = veel momenten; standaard 4, en 5 is nog steeds behoudend), het maximum aantal clips per sessie en hoeveel schijfruimte de map
`Video's\CaptureView` mag gebruiken. Is een limiet bereikt, dan wordt er niets meer bewaard (er wordt nooit
iets weggegooid). De clips worden niet opnieuw gecodeerd: het beeld komt direct uit de buffer van
"Nog een keer", dus opslaan kost ongeveer een tiende seconde.

## Clips terugkijken

In het paneel (Tab) staan onder **Clips** je bewaarde momenten, de nieuwste bovenaan (**Map openen** toont
`Video's\CaptureView`). Klik op een clip: hij speelt af in het CaptureView-venster zelf, dus je vrienden in de
stream kijken mee, met filmbalken, **"Terugkijken."** en de tijd. Alleen zolang er een clip speelt werkt de
bediening (zoals in LivePlay); daarbuiten blijft het scherm puur gameplay.

| Toets | Wat |
|---|---|
| Spatie | Pauze / verder |
| ← / → | 5 s terug / vooruit |
| ↑ / ↓ | Snelheid 1× / 0,5× |
| Esc of R | Meteen terug naar live |

## Beeld

In het paneel onder **Beeld**: **Scherpte** (verscherpen door de videokaart, handig bij een groot venster op een
1440p-scherm), **Helderheid**, **Contrast**, **Verzadiging**, en **Volledig kleurbereik (0–255)**. Ziet het beeld
er flets uit (grijs in plaats van zwart), of juist te donker met dichtgelopen schaduwen, zet dan het kleurbereik
om; het hoort hetzelfde te staan als **RGB-bereik** op de PS5. **Standaard** zet alles terug.

## Met Windows starten

Zet in het paneel onder **Opstarten** **Met Windows starten** aan. CaptureView start dan onzichtbaar in het
systeemvak en verschijnt zodra de PS5 beeld geeft. Na 5 minuten zonder beeld gaat hij terug naar het
systeemvak. Rechtsklik op het pictogram: **Openen** of **Afsluiten**. Let op: zolang CaptureView wacht, houdt
hij de kaart bezet (OBS kan er dan niet bij).

## Sessiekaart

Als je CaptureView sluit (of als er 5 minuten geen beeld meer is, bijvoorbeeld omdat de PS5 uit is),
verschijnt een **sessiekaart**: hoe lang je gespeeld hebt, het scherpste beeld van de sessie en de top 3
momenten. Vul eventueel de naam van het spel in; die komt dan als titel op de kaart (en wordt onthouden
voor de volgende keer). Met **Kopieer naar klembord** plak je de kaart zo in Discord; **Open map** toont
`sessie.png` in de map van de sessie (`Video's\CaptureView\<datum tijd>\`).

Het scherpste beeld wordt elke 5 seconden bepaald (Laplace-variantie op een kopie van het frame, op de
achtergrond); zwarte laadschermen tellen niet mee. Sessies korter dan 2 minuten krijgen geen kaart.
Instellingen in `settings.json`: `SessionCardEnabled`, `SessionCardIdleMinutes`, `SessionCardMinMinutes`.

## Sneltoetsen

| Toets | Wat |
|---|---|
| F11, F, Enter, dubbelklik | Volledig scherm aan/uit |
| M | Geluid aan/uit |
| S of F1 | Statusbalk tonen/verbergen |
| Tab, I, rechtermuisknop | Instellingenpaneel |
| 1 | Venster op ware grootte (1920 × 1080) |
| Esc | Paneel sluiten / volledig scherm uit |
| R, Ctrl+Alt+R | Nog een keer (laatste 10 s vertraagd); nogmaals = terug naar live |
| B, Ctrl+Alt+B | Moment bewaren (clip van 10 s ervoor + 5 s erna) |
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
