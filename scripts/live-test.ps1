#requires -Version 7
param([string[]]$Suite='all',[string[]]$Case,[switch]$RetryFailed,[switch]$Report,[switch]$AllowOnline,
    [string]$World='放松苔原',[string]$Player='t',
    [string]$TmlPath='F:\SteamLibrary\steamapps\common\tModLoader',[int]$Timeout=420)
$options=@('--suite',($Suite -join ','),'--world',$World,'--player',$Player,'--tml',$TmlPath,'--timeout',$Timeout)
if($Case){$options+=@('--case',($Case -join ','))}
if($AllowOnline){$options+='--allow-online'}
if($RetryFailed){$options+='--retry'}
if($Report){$options+='--report'}
python -X utf8 "$PSScriptRoot/../tools/Gameplay.LiveTest/run.py" @options
exit $LASTEXITCODE
