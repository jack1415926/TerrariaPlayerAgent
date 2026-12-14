param(
    [Parameter(Mandatory)][string]$WorldName,
    [Parameter(Mandatory)][string]$PlayerName,
    [string]$SourceProfile
)

$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path $PSScriptRoot -Parent
if (!$SourceProfile) { $SourceProfile = Join-Path $projectRoot '.local/tModLoader' }
$source = (Resolve-Path -LiteralPath $SourceProfile).Path
foreach ($name in $WorldName, $PlayerName) {
    if ($name -in '.', '..' -or $name.IndexOfAny([IO.Path]::GetInvalidFileNameChars()) -ge 0) {
        throw 'Specify a world and player name without a path or file extension.'
    }
}

# Pair the vanilla and tModLoader save files so the same AI profile and world revision load together.
$saves = @("Worlds/$WorldName.wld", "Worlds/$WorldName.twld", "Players/$PlayerName.plr", "Players/$PlayerName.tplr")
foreach ($file in $saves) {
    if (!(Test-Path -LiteralPath (Join-Path $source $file) -PathType Leaf)) { throw "Missing paired save: $file" }
}
$package = Join-Path $projectRoot '.local/tModLoader/Mods/TerrariaPlayerAgent.tmod'
if (!(Test-Path -LiteralPath $package -PathType Leaf)) { throw 'Build the candidate mod first.' }

$root = Join-Path $projectRoot '.local/regression-profiles'
New-Item -ItemType Directory -Force -Path $root | Out-Null
$profile = Join-Path $root ((Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Path $profile | Out-Null
foreach ($folder in 'Worlds', 'Players', 'Mods') {
    New-Item -ItemType Directory -Path (Join-Path $profile $folder) | Out-Null
}
foreach ($file in $saves) {
    Copy-Item -LiteralPath (Join-Path $source $file) -Destination (Join-Path $profile $file)
}
Copy-Item -LiteralPath $package -Destination (Join-Path $profile 'Mods/TerrariaPlayerAgent.tmod')
Set-Content -LiteralPath (Join-Path $profile 'Mods/enabled.json') -Value '["TerrariaPlayerAgent"]' -Encoding utf8
Write-Output $profile
