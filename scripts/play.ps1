param([string]$TmlPath = 'F:\SteamLibrary\steamapps\common\tModLoader', [switch]$MultiplayerBridge, [switch]$MultiplayerAgent, [switch]$MultiplayerTestEquip, [switch]$MultiplayerTestControls = $true, [switch]$NormalPlay, [string]$RegressionProfile, [switch]$MagicStorage)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path $PSScriptRoot -Parent
$profile = Join-Path $projectRoot '.local\tModLoader'
if ($RegressionProfile) {
    $profile = (Resolve-Path -LiteralPath $RegressionProfile).Path
    $regressionRoot = Join-Path $projectRoot '.local\regression-profiles'
    if (![string]::Equals((Split-Path $profile -Parent), $regressionRoot, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Use scripts/new-regression-profile.ps1 to create an isolated regression profile.'
    }
}
$modFile = Join-Path $profile 'Mods\TerrariaPlayerAgent.tmod'
if (-not (Test-Path -LiteralPath $modFile)) { throw 'Build first: ./scripts/build.ps1' }
if (!$NormalPlay -and !$MultiplayerBridge -and !$PSBoundParameters.ContainsKey('MultiplayerAgent')) {
    $MultiplayerAgent = $true
}
# Only this project's isolated profile is configured. Existing mod lists and saves are untouched.
if ($NormalPlay -and $MultiplayerTestEquip) { throw 'Normal play cannot grant test equipment.' }
$mods = if ($NormalPlay) { '["TerrariaPlayerAgent"]' } else { '["TerrariaPlayerAgent","CheatSheet","HEROsMod"]' }
if ($MagicStorage) {
    $mods = ConvertTo-Json -InputObject (@($mods | ConvertFrom-Json) + @('SerousCommonLib','MagicStorage')) -Compress
}
Set-Content -LiteralPath (Join-Path $profile 'Mods\enabled.json') -Value $mods -Encoding utf8
$launchOptions = @{}
$environment = @{ TPA_NORMAL_PLAY = if ($NormalPlay) { '1' } else { '0' } }
# Host & Play forwards neither -tpatest nor custom flags, but its server inherits the environment.
if ($MultiplayerBridge -or $MultiplayerAgent -or $NormalPlay) { $environment.TPA_MP_READONLY_BRIDGE = '1' }
if ($MultiplayerAgent -or $NormalPlay) { $environment.TPA_MP_AGENT = '1' }
elseif ($MultiplayerBridge) { $environment.TPA_MP_AGENT = '0' }
# Test equipment is a separate opt-in; normal -MultiplayerAgent sessions stay fixture-free.
if ($MultiplayerTestEquip) { $environment.TPA_MP_TEST_EQUIP = '1' }
else { $environment.TPA_MP_TEST_EQUIP = '0' }
if ($NormalPlay) { $MultiplayerTestControls = $false }
$environment.TPA_MP_TEST_CONTROLS = if ($MultiplayerTestControls) { '1' } else { '0' }
if ($environment.Count -gt 0) { $launchOptions.Environment = $environment }
$gameArguments = @('tModLoader.dll', '-tmlsavedirectory', ('"' + $profile + '"'))
if (-not $NormalPlay) { $gameArguments += '-tpatest' }
Start-Process @launchOptions -FilePath (Join-Path $TmlPath 'dotnet\dotnet.exe') -WorkingDirectory $TmlPath `
    -ArgumentList $gameArguments -WindowStyle Hidden
