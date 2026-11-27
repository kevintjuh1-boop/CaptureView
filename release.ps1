# Publiceert een nieuwe versie op GitHub, zodat de in-app updater hem vindt.
#   .\release.ps1 -Version 1.1.0 -Notes "Wat er nieuw is"
# Zet de versie in het project, bouwt de exe, commit + tag, pusht en maakt een GitHub Release
# met CaptureView.exe als bijlage. Vereist: dotnet SDK en een ingelogde gh (GitHub CLI).
param(
    [Parameter(Mandatory)] [string]$Version,
    [string]$Notes = ""
)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw "Versie moet de vorm 1.2.3 hebben" }
if (git status --porcelain) { throw "Er staan nog niet-gecommitte wijzigingen; commit die eerst." }

$csproj = 'src\CaptureView.csproj'
$text = [IO.File]::ReadAllText($csproj)
$text = [regex]::Replace($text, '<Version>[^<]*</Version>', "<Version>$Version</Version>")
[IO.File]::WriteAllText($csproj, $text)

dotnet publish src -c Release -o publish
if ($LASTEXITCODE) { throw "Bouwen mislukt" }

git add $csproj
git commit -m "Versie $Version" | Out-Null
git tag "v$Version"
git push origin HEAD --tags
if ($LASTEXITCODE) { throw "Pushen mislukt" }

if (-not $Notes) { $Notes = "CaptureView $Version" }
gh release create "v$Version" "publish\CaptureView.exe" --title "CaptureView $Version" --notes $Notes
if ($LASTEXITCODE) { throw "Release maken mislukt" }
Write-Host "Versie $Version staat online; de app biedt hem aan bij de volgende start."
