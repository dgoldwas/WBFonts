param(
  [string]$Compiler = "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
  # Installs the new Setup.exe into Program Files\WarmButter\WBFonts after building it (asks for elevation).
  [switch]$Install,
  # Exercises the installer without elevation: installs a per-user variant into a temporary folder,
  # starts the installed app, then uninstalls it again.
  [switch]$Verify,
  # Publishes the Setup.exe as GitHub release v<version>, with that version's section of CHANGELOG.md as its notes.
  [switch]$Release
)
$ErrorActionPreference = 'Stop'
$repo = 'dgoldwas/WBFonts'
if (!(Test-Path -LiteralPath $Compiler)) { throw "Inno Setup compiler not found: $Compiler" }
if ($Release -and $Verify) { throw 'Use -Release and -Verify separately; -Verify builds a test installer.' }
if ($Release -and (& git -C $PSScriptRoot status --porcelain)) { throw 'Commit your changes before releasing, so the release tag matches the build.' }

Push-Location $PSScriptRoot
try {
  $app = 'src\WBFonts.App\WBFonts.App.csproj'
  $cli = 'src\WBFonts.Cli\WBFonts.Cli.csproj'
  $version = (dotnet msbuild $app -getProperty:Version).Trim()
  if ($LASTEXITCODE -ne 0 -or $version -notmatch '^\d{4}\.\d{2}\.\d{2}(\.\d+)?$') { throw "Unexpected version '$version'." }
  $payload = Join-Path $PSScriptRoot 'obj\installer-payload'
  if (Test-Path -LiteralPath $payload) { Remove-Item -LiteralPath $payload -Recurse -Force }
  foreach ($project in $app, $cli) {
    # Each program is one framework-dependent exe that runs on the machine-wide .NET 8 Desktop Runtime, which
    # Setup installs when it is missing and every installed Warm Butter .NET app shares. SQLite's native library
    # stays inside the exe. (Single-file compression is only available to self-contained builds.)
    dotnet publish $project -c Release -r win-x64 --self-contained false `
      -p:PublishSingleFile=true `
      -p:IncludeNativeLibrariesForSelfExtract=true `
      -p:DebugType=none `
      -p:Version=$version `
      -v:quiet -nologo `
      -o $payload
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish of $project failed with exit code $LASTEXITCODE" }
  }
  $defines = @("/DAppVersion=$version", "/DPayloadRoot=$payload")
  if ($Verify) { $defines += '/DPerUserTest=1' }
  & $Compiler /Qp @defines (Join-Path $PSScriptRoot 'installer\WBFonts.iss')
  if ($LASTEXITCODE -ne 0) { throw 'Installer compilation failed' }
}
finally {
  Pop-Location
}
$suffix = if ($Verify) { '-test' } else { '' }
$setup = Join-Path $PSScriptRoot "artifacts\WBFonts-$version-Setup$suffix.exe"
Write-Output "Built $setup ($([math]::Round((Get-Item -LiteralPath $setup).Length / 1MB, 1)) MB, SHA-256 $((Get-FileHash -LiteralPath $setup -Algorithm SHA256).Hash))."

if ($Verify) {
  $target = Join-Path ([IO.Path]::GetTempPath()) "wbfonts-install-test-$([guid]::NewGuid().ToString('N'))"
  $data = Join-Path $target 'data'
  $process = Start-Process -FilePath $setup -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/TASKS=cli', "/DIR=`"$target\app`"" -Wait -PassThru
  if ($process.ExitCode -ne 0) { throw "Test setup exited with code $($process.ExitCode)." }
  try {
    $exe = Join-Path $target 'app\WBFonts.exe'
    if ((Get-Item -LiteralPath $exe).VersionInfo.ProductVersion -ne $version) { throw "Installed WBFonts.exe does not report version $version." }
    # The command-line tool opens the catalog, which proves the bundled SQLite library loads from a single-file exe
    # running on the shared .NET runtime.
    $status = & (Join-Path $target 'app\wbfonts-cli.exe') --data $data status
    if ($LASTEXITCODE -ne 0) { throw "Installed wbfonts-cli.exe failed: $status" }
    $env:WBFONTS_DATA = $data
    # On a desktop nobody sees, so nothing appears on the screen.
    . (Join-Path $PSScriptRoot 'tools\HiddenDesktop.ps1')
    $running = Start-Hidden $exe '--background'
    Start-Sleep -Seconds 6
    if ($running.HasExited) { throw "Installed WBFonts.exe exited with code $($running.ExitCode) instead of staying in the notification area." }
    if (![HiddenDesktop]::Has($running.Id)) { throw 'Installed WBFonts.exe is not on the hidden desktop.' }
    Stop-Process -Id $running.Id -Force
    $running.WaitForExit()
    Write-Output "Verified: installed $version to $target\app, the command-line tool ran, and the app started and stayed running."
  }
  finally {
    $env:WBFONTS_DATA = $null
    $uninstaller = Join-Path $target 'app\unins000.exe'
    if (Test-Path -LiteralPath $uninstaller) { Start-Process -FilePath $uninstaller -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART' -Wait }
    Start-Sleep -Seconds 1
    if (Test-Path -LiteralPath $target) { Remove-Item -LiteralPath $target -Recurse -Force -ErrorAction SilentlyContinue }
    Remove-Item -LiteralPath $setup -Force -ErrorAction SilentlyContinue
  }
}

if ($Install) {
  # Setup elevates through UAC and closes a running WBFonts itself.
  $process = Start-Process -FilePath $setup -ArgumentList '/SILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/CLOSEAPPLICATIONS' -Verb RunAs -Wait -PassThru
  if ($process.ExitCode -ne 0) { throw "Setup exited with code $($process.ExitCode)." }
  $installed = Join-Path $env:ProgramFiles 'WarmButter\WBFonts\WBFonts.exe'
  if ((Get-Item -LiteralPath $installed).VersionInfo.ProductVersion -ne $version) { throw "Installed WBFonts.exe does not report version $version." }
  Write-Output "Installed WBFonts $version to $(Split-Path $installed)."
}

if ($Release) {
  $tag = "v$version"
  # The notes are everything under this version's heading in the changelog, up to the next version.
  $lines = @(Get-Content -LiteralPath (Join-Path $PSScriptRoot 'CHANGELOG.md') -Encoding UTF8)
  $heading = "## $version"
  $start = -1
  for ($i = 0; $i -lt $lines.Count; $i++) {
    if ($lines[$i] -eq $heading -or $lines[$i].StartsWith("$heading ")) { $start = $i; break }
  }
  if ($start -lt 0) { throw "CHANGELOG.md has no section headed '$heading'." }
  $end = $lines.Count
  for ($i = $start + 1; $i -lt $lines.Count; $i++) {
    if ($lines[$i].StartsWith('## ')) { $end = $i; break }
  }
  $body = $lines[($start + 1)..($end - 1)]
  $notes = Join-Path ([IO.Path]::GetTempPath()) "wbfonts-release-notes-$version.md"
  # Written without a byte-order mark, which would otherwise show up as a stray character at the top of the notes.
  [IO.File]::WriteAllText($notes, ($body -join "`n").Trim(), (New-Object System.Text.UTF8Encoding $false))
  try {
    # Tag the commit that was built, and only once GitHub has it.
    $commit = (& git -C $PSScriptRoot rev-parse HEAD).Trim()
    & git -C $PSScriptRoot fetch --quiet origin
    if (-not (& git -C $PSScriptRoot branch -r --contains $commit)) { throw 'Push this commit before releasing.' }
    & gh release create $tag $setup --repo $repo --target $commit --title "WBFonts $version" --notes-file $notes
    if ($LASTEXITCODE -ne 0) { throw "Creating GitHub release $tag failed." }
    Write-Output "Released $tag."
  }
  finally { Remove-Item -LiteralPath $notes -Force -ErrorAction SilentlyContinue }
}

# Keep only the newest installer on disk. A cleanup problem must not make a finished build look failed.
try { & (Join-Path $PSScriptRoot 'prune-installers.ps1') -JustBuilt $setup }
catch { Write-Warning "Could not clean up older builds: $($_.Exception.Message)" }
