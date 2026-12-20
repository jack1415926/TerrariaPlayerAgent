param([ValidateSet("A","B")] [string]$Mode = "B", [string]$TmlPath = 'F:\SteamLibrary\steamapps\common\tModLoader')
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot\..\..").Path
$profileDir = Join-Path $root ".local\storage-check-$Mode"
$mods = Join-Path $profileDir "Mods"
New-Item -ItemType Directory -Path $mods -Force | Out-Null
$names = @('TerrariaPlayerAgent')
if ($Mode -eq 'B') {
    $workshop = Join-Path $TmlPath '..\..\workshop\content\1281930'
    Copy-Item "$workshop\2563309347\2025.7\MagicStorage.tmod" $mods
    Copy-Item "$workshop\2908170107\2026.9\SerousCommonLib.tmod" $mods
    $names += 'MagicStorage','SerousCommonLib'
}
dotnet build "$root\TerrariaPlayerAgent.csproj" --nologo "-p:TmlInstallPath=$TmlPath" -p:StorageSelfCheck=true "-p:ExtraBuildModFlags=-tmlsavedirectory $profileDir" "-p:OutputPath=$profileDir\bin"
if ($LASTEXITCODE) { throw 'Test build failed' }
ConvertTo-Json -InputObject $names | Set-Content "$mods\enabled.json"
$world = Join-Path $profileDir 'Worlds\TPA11C.wld'
$log = Join-Path $profileDir 'check.log'
$arguments = @('tModLoader.dll','-server','-nosteam','-noupnp','-ip','127.0.0.1','-port','32761','-password',[guid]::NewGuid().ToString('N'),
    '-tmlsavedirectory',$profileDir,'-world',$world,'-autocreate','1','-worldname','TPA11C')
$server = Start-Process "$TmlPath\dotnet\dotnet.exe" -ArgumentList $arguments -Environment @{TPA_STORAGE_TEST=$Mode} -WorkingDirectory $TmlPath -WindowStyle Hidden -PassThru -RedirectStandardOutput $log -RedirectStandardError "$profileDir\error.log"
if (!$server.WaitForExit(150000)) {
    $server.Kill()
    throw "Timeout, inspect $log"
}
Get-Content $log -Tail 24
if ($server.ExitCode -ne 0 -or !(Select-String -Path $log -SimpleMatch "11C COMPLETE $Mode")) { throw "Storage test failed, inspect $log" }
