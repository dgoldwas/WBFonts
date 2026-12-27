# Keeps only the newest build of each kind of install file listed below; the build scripts run it after a successful build.
#   -WhatIf      preview what would be removed
#   -JustBuilt   a file that is always kept, even when it is an older version being rebuilt
# Only versioned names directly inside the listed folders count. Published GitHub releases are not touched.
[CmdletBinding(SupportsShouldProcess)]
param([string]$JustBuilt)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$kinds = @(
    @{ Folder = 'artifacts'; Pattern = '^WBFonts-(?<v>\d+(?:\.\d+){2,3})-Setup\.exe$' }
)
$justBuiltName = if ($JustBuilt) { Split-Path -Leaf $JustBuilt } else { '' }
foreach ($kind in $kinds) {
    $folder = Get-Item -LiteralPath (Join-Path $root $kind.Folder) -Force -ErrorAction SilentlyContinue
    if (!$folder) { continue }
    if ($folder.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Expected a real folder, not a link: $($folder.FullName)" }
    $builds = @(foreach ($item in Get-ChildItem -LiteralPath $folder.FullName -Force) {
        if ($item.PSIsContainer -ne [bool]$kind.Directory -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) { continue }
        $match = [regex]::Match($item.Name, $kind.Pattern)
        if ($match.Success) { [pscustomobject]@{ Item = $item; Version = [version]$match.Groups['v'].Value } }
    })
    foreach ($old in $builds | Sort-Object Version -Descending | Select-Object -Skip 1) {
        if ($old.Item.Name -eq $justBuiltName) { continue }
        if (!$PSCmdlet.ShouldProcess($old.Item.FullName, 'Remove old build')) { continue }
        # A file in use must not fail the build; the next run removes it.
        try {
            Remove-Item -LiteralPath $old.Item.FullName -Recurse -Force -ErrorAction Stop
            Write-Host "Removed old build $($old.Item.Name)"
        }
        catch { Write-Warning "Could not remove $($old.Item.FullName): $($_.Exception.Message)" }
    }
}
