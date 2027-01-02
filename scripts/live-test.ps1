#requires -Version 7
param([string[]]$Suite='all',[string[]]$Case,[string[]]$ExtraMods,[switch]$RetryFailed,[string]$RerunFailed,[switch]$FailFast,[int]$WaitLock=0,[switch]$Report,[switch]$AllowOnline,
    [string]$World='放松苔原',[string]$Player='t',[string]$Difficulty='master',[string]$Baseline,[string]$FromRun,[string]$Recover,[string]$CleanRun,[switch]$Reverse,[switch]$List,
    [switch]$NewOnly,[switch]$Stop,[switch]$Soak,[switch]$NoCache,[switch]$Brief,[switch]$Diagnose,[switch]$Validate,[switch]$CompileCheck,[switch]$Fast,[switch]$Changed,
    [switch]$Prune,[int]$Keep=10,[int]$MaxRequests=4,[int]$MaxCases=1,[int]$Repeat=1,[int]$BootRetries=1,[string]$View='auto',
    [string]$TmlPath='F:\SteamLibrary\steamapps\common\tModLoader',[int]$Timeout=1200,
    [switch]$Replay,[switch]$Compress,[switch]$NoCompress,[switch]$Serial,[string]$Resume,[string[]]$Aggregate,
    [string]$Window,[Nullable[int]]$AroundInjury=$null,[Nullable[double]]$Tail=$null,
    [switch]$History,[int]$Last=10,[string[]]$Compare,[string]$CheckpointWorld,[string]$Pipeline,[switch]$ListWorlds,[switch]$SkipFixtureCheck)
if($Soak){$Suite='soak'}
$options=@('--suite',($Suite -join ','),'--world',$World,'--player',$Player,'--difficulty',$Difficulty,'--tml',$TmlPath,'--timeout',$Timeout,'--max-requests',$MaxRequests,'--max-cases',$MaxCases,'--keep',$Keep,'--repeat',$Repeat,'--boot-retries',$BootRetries,'--wait-lock',$WaitLock,'--view',$View,'--last',$Last)
if($Replay){$options+='--replay'}
if($Compress){$options+='--compress'}
if($NoCompress){$options+='--no-compress'}
if($Serial){$options+='--serial'}
if($Resume){$options+=@('--resume',$Resume)}
if($Aggregate){$options+=@('--aggregate',($Aggregate -join ','))}
if($Compare){$options+=@('--compare',($Compare -join ','))}
if($History){$options+='--history'}
if($Window){$options+=@('--window',$Window)}
if($null -ne $AroundInjury){$options+=@('--around-injury',$AroundInjury)}
if($null -ne $Tail){$options+=@('--tail',$Tail)}
if($CheckpointWorld){$options+=@('--checkpoint-world',$CheckpointWorld)}
if($Pipeline){$options+=@('--pipeline',$Pipeline)}
if($ListWorlds){$options+='--list-worlds'}
if($SkipFixtureCheck){$options+='--skip-fixture-check'}
if($Case){$options+=@('--case',($Case -join ','))}
if($ExtraMods){$options+=@('--extra-mods',($ExtraMods -join ','))}
if($Baseline){$options+=@('--baseline',$Baseline)}
if($FromRun){$options+=@("--from-run",$FromRun)}
if($RerunFailed){$options+=@("--rerun-failed",$RerunFailed)}
if($Recover){$options+=@("--recover",$Recover)}
if($CleanRun){$options+=@("--clean",$CleanRun)}
if($AllowOnline){$options+='--allow-online'}
if($RetryFailed){$options+='--retry'}
if($FailFast){$options+='--fail-fast'}
if($Report){$options+='--report'}
if($List){$options+='--list'}
if($Reverse){$options+='--reverse'}
if($NewOnly){$options+='--new-only'}
if($Stop){$options+='--stop'}
if($NoCache){$options+='--no-cache'}
if($Brief){$options+='--brief'}
if($Diagnose){$options+='--diagnose'}
if($Validate){$options+='--validate'}
if($CompileCheck){$options+='--compile-check'}
if($Fast){$options+='--fast'}
if($Changed){$options+='--changed'}
if($Prune){$options+='--prune'}
python -X utf8 "$PSScriptRoot/../tools/Gameplay.LiveTest/run.py" @options
exit $LASTEXITCODE
