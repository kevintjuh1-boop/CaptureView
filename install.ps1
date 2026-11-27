# Installeert CaptureView voor deze gebruiker (geen beheerdersrechten nodig):
# kopieert de exe naar %LOCALAPPDATA%\Programs\CaptureView en maakt snelkoppelingen
# in het Startmenu en op het bureaublad. Opnieuw draaien = bijwerken.
# Verwijderen: .\install.ps1 -Uninstall
param([switch]$Uninstall)

$ErrorActionPreference = 'Stop'
$target   = Join-Path $env:LOCALAPPDATA 'Programs\CaptureView'
$exe      = Join-Path $target 'CaptureView.exe'
$startLnk = Join-Path ([Environment]::GetFolderPath('Programs')) 'CaptureView.lnk'
$deskLnk  = Join-Path ([Environment]::GetFolderPath('Desktop')) 'CaptureView.lnk'

# Een draaiende CaptureView netjes sluiten, anders is de exe vergrendeld.
Get-Process CaptureView -ErrorAction SilentlyContinue | ForEach-Object {
    $_.CloseMainWindow() | Out-Null
    if (-not $_.WaitForExit(5000)) { $_.Kill() }
}

if ($Uninstall) {
    Remove-Item $startLnk, $deskLnk -ErrorAction SilentlyContinue
    Remove-Item $target -Recurse -Force -ErrorAction SilentlyContinue
    Write-Host 'CaptureView verwijderd (instellingen in %APPDATA%\CaptureView blijven staan).'
    return
}

$source = Join-Path $PSScriptRoot 'publish\CaptureView.exe'
if (-not (Test-Path $source)) { throw "Niet gevonden: $source. Bouw eerst: dotnet publish src -c Release -o publish" }

New-Item -ItemType Directory -Force $target | Out-Null
Copy-Item $source $exe -Force

$shell = New-Object -ComObject WScript.Shell
foreach ($lnk in $startLnk, $deskLnk) {
    $s = $shell.CreateShortcut($lnk)
    $s.TargetPath = $exe
    $s.WorkingDirectory = $target
    $s.IconLocation = "$exe,0"
    $s.Description = 'Capture-kaart tonen en delen in Discord'
    $s.Save()
}
Write-Host "CaptureView geïnstalleerd in $target (Startmenu + bureaublad)."
