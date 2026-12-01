# Renders the README screenshots into docs\screenshots from the real WBFonts windows.
#
# The first run builds a demo library of free Google Fonts in -DataFolder (default %LOCALAPPDATA%\WBFonts-Demo): three libraries
# with sets, favourites, tags and a note. Your own library database is never opened. Windows Fonts and Adobe Fonts
# show what this PC has, as they would in the app.
#
# The windows are drawn off-screen (RenderTargetBitmap), so this works with the screen locked. A few demo fonts are
# activated for the shots and deactivated again at the end.
param(
    [string]$DataFolder = (Join-Path $env:LOCALAPPDATA 'WBFonts-Demo'),
    [string]$OutFolder = (Join-Path $PSScriptRoot '..\docs\screenshots'),
    [switch]$Rebuild  # delete the demo library and build it again
)
$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot 'Screenshots\Screenshots.csproj'
dotnet build $project -c Release -v q --nologo
if ($LASTEXITCODE) { throw 'Build failed.' }
$exe = Join-Path $PSScriptRoot 'Screenshots\bin\Release\net8.0-windows\Screenshots.exe'

if ($Rebuild -and (Test-Path $DataFolder)) { Remove-Item $DataFolder -Recurse -Force }
if (-not (Test-Path (Join-Path $DataFolder 'wbfonts.db'))) {
    & $exe build-demo $DataFolder
    if ($LASTEXITCODE) { throw 'Building the demo library failed.' }
}
& $exe shoot $DataFolder (Resolve-Path -LiteralPath (New-Item -ItemType Directory -Force $OutFolder)).Path
if ($LASTEXITCODE) { throw 'Taking the screenshots failed.' }
