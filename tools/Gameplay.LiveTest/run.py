import argparse
import evidence
from analysis_report import enrich
from lifecycle import Job
import hashlib
import json
import os
import platform
import re
import shutil
import socket
import subprocess as sp
import time
import uuid
from datetime import datetime
from pathlib import Path

TOOLS = Path(__file__).resolve().parent
ROOT = TOOLS.parents[1]
BASE = ROOT / '.local/live-tests'
MOD = 'TerrariaPlayerAgent'


def read(path):
    return json.loads(path.read_text('utf-8-sig'))


def catalog_rows():
    rows=[row for path in sorted(TOOLS.glob('*.json')) for row in read(path)]
    ids=set()
    for row in rows:
        key=row['id']
        if not re.fullmatch('[a-z0-9-]+',key) or key in ids or row.get('requires') and row['requires'] not in ids:
            raise ValueError('Duplicate, unsafe ID or invalid dependency: '+key)
        ids.add(key)
    return rows


def run_folder(name):
    if not re.fullmatch(r'[0-9]{8}-[0-9]{6}-[a-f0-9]{8}',name):
        raise ValueError('Use a run ID only')
    path=BASE/name
    if not path.is_dir() or path.resolve()!=path.absolute():
        raise ValueError('Run folder missing or redirected')
    return path


def clean(name):
    folder=run_folder(name)
    lease=Job(BASE)
    try:
        # Require v2 markers. Retain reports, traces, build log, mod, saves and first-version runs.
        if not (folder/'manifest.json').is_file() or not (folder/'report.json').is_file():
            raise ValueError('Only completed v2 runs can be cleaned')
        if read(folder/'manifest.json').get('runId')!=name:
            raise ValueError('Manifest does not own this run')
        for sub in ('bin','obj'):
            target=folder/MOD/sub
            if target.is_dir() and target.absolute()==target.resolve():
                shutil.rmtree(target)
    finally:
        lease.close()


def select(args):
    catalog = catalog_rows()
    if args.report or args.retry:
        last = (run_folder(args.from_run)/'report.json' if getattr(args,'from_run',None)
                else max(BASE.glob('*/report.json'),key=lambda p:p.stat().st_mtime,default=None))
        if not last: raise ValueError('No completed report')
        if args.report:
            print(last.with_suffix('.md').read_text('utf8'))
            return []
        history=read(last)
        args.case = ','.join(r['id'] for r in history['results'] if r['status'] not in ('PASS','SKIP'))
        if not getattr(args,'baseline',None): args.baseline=history
        if args.case and any(r.get('suite')=='protocol' for r in history['results']):
            args.suite='protocol'
            args.case=None
            return [c for c in catalog if c['suite']=='protocol']
        if not args.case:
            print('Nothing to retry')
            return []
    field = 'id' if args.case else 'suite'
    names = set((args.case or args.suite).split(','))
    if not args.case and names == {'all'}:
        return [c for c in catalog if c["suite"] not in ("model","soak","protocol")]
    unknown = names - {c[field] for c in catalog}
    if unknown:
        raise ValueError(unknown)
    selected = {c['id'] for c in catalog if c[field] in names}
    for case in reversed(catalog):
        if case['id'] in selected and case.get('requires'):
            selected.add(case['requires'])
    return [c for c in catalog if c['id'] in selected]


def model_enabled(args, cases):
    if not any(t['suite']=='model' for t in cases):
        return False
    if args.suite != 'model' or not args.allow_online or any(t['suite']!='model' for t in cases):
        raise ValueError('Model calls require explicit -Suite model -AllowOnline')
    if not os.environ.get('TPA_API_KEY'):
        raise ValueError('Model suite requires a server API key in TPA_API_KEY')
    return True


def exit_code(results):
    if not results or any(r['status'] == 'ERROR' for r in results):
        return 2
    return int(any(r['status'] != 'PASS' for r in results))


def diagnostic_frames(tml, folder, side):
    # tML writes a shared install log. Only read the current session and keep
    # exception types and mod source locations, never request bodies or config.
    path = tml / 'tModLoader-Logs' / (side + '.log')
    try:
        lines = path.read_text('utf8', errors='replace').splitlines()
    except OSError:
        return []
    if not any('Launch Parameters:' in s and str(folder) in s for s in lines[:20]):
        return []
    frames = []
    stamp=''
    for i, line in enumerate(lines):
        if line.startswith('['): stamp=line[1:13]
        match = re.match(r'([\w.]+Exception):', line)
        if not match:
            continue
        for frame in lines[i+1:i+10]:
            if not frame.startswith('   at '):
                break
            if frame.startswith('   at TerrariaPlayerAgent.'):
                frames.append(dict(exception=match[1],frame=frame.strip(),**({'time':stamp} if stamp else {})))
                break
    return frames


def own_listener(process, port):
    # Do not send a player save to an unrelated service if the port was taken after bind.
    endpoint='127.0.0.1:'+port
    rows=sp.check_output(['netstat.exe','-ano','-p','tcp'], timeout=5,
                         creationflags=sp.CREATE_NO_WINDOW).decode('ascii',errors='replace')
    for row in rows.splitlines():
        fields=row.split()
        if len(fields)==5 and fields[1]==endpoint and fields[2]=='0.0.0.0:0':
            if int(fields[-1])!=process.pid:
                raise RuntimeError('Loopback port already owned by another process')
            return True
    return False


def run(args, cases):
    online = model_enabled(args, cases)
    protocol = any(c['suite']=='protocol' for c in cases)
    if protocol and (args.suite!='protocol' or [c['id'] for c in cases]!=['protocol-late','protocol-take','protocol-limit']):
        raise ValueError('Offline fixture requires the complete ordered -Suite protocol')
    if any(c['suite']=='soak' for c in cases) and len(cases)!=1:
        raise ValueError('Run stability separately')
    if online and not (1<=len(cases)<=args.max_cases<=20 and 1<=args.max_requests<=50):
        raise ValueError('Invalid online budget')
    lease=Job(BASE)
    start = datetime.now()
    folder = BASE / (start.strftime('%Y%m%d-%H%M%S-') + uuid.uuid4().hex[:8])
    folder.mkdir(parents=True)
    print(folder, flush=True)
    (folder/'active').touch()
    src = folder / MOD
    server = src / '.local/tModLoader'
    client = folder / 'client'
    tml = args.tml.resolve()
    env = {k: v for k, v in os.environ.items() if not k.upper().startswith(('TPA_', 'DEEPSEEK_', 'OPENAI_'))}
    env.update(TPA_LIVE_DIR=str(folder), TPA_MP_TEST_CONTROLS='1')
    env['TPA_LIVE_MAX_REQUESTS']=str(args.max_requests if online else 2 if protocol else 0)
    env['TPA_LIVE_TRANSPORT']='online' if online else 'fixture' if protocol else 'off'
    with socket.socket() as sock:
        sock.bind(('127.0.0.1', 0))
        port = str(sock.getsockname()[1])
    processes = []
    report = dict(online=online, start=start.isoformat(), os=platform.platform(), tml=str(tml), world=args.world, player=args.player,
                  commit=sp.check_output(['git', 'rev-parse', 'HEAD'], cwd=ROOT, text=True).strip())

    report['runId']=folder.name
    report['transport']=env['TPA_LIVE_TRANSPORT']
    report['requestLimit']=int(env['TPA_LIVE_MAX_REQUESTS'])
    report['catalogIds']=[c['id'] for c in catalog_rows()]
    report['gitStatus']=sp.check_output(['git','status','--short'],cwd=ROOT,text=True,encoding='utf8',errors='replace').splitlines()
    evidence.atomic(folder/'cases.json',json.dumps(cases,ensure_ascii=False))
    evidence.atomic(folder/'manifest.json',json.dumps(report,ensure_ascii=False))
    reload=False
    diagnostics={'server':[],'client':[]}

    def launch(name, profile, *options):
        cmd = [tml / 'dotnet/dotnet.exe', 'tModLoader.dll', '-tmlsavedirectory', profile,
               '-port', port, '-lang', '7', '-tpatest', *options]
        child_env = env.copy()
        if reload: child_env['TPA_LIVE_RELOAD']='1'
        if name == 'server' and online:
            for key in ('TPA_API_KEY','TPA_API_BASE_URL','TPA_MODEL'):
                if key in os.environ:
                    child_env[key] = os.environ[key]
        info = sp.STARTUPINFO()
        info.dwFlags |= sp.STARTF_USESHOWWINDOW
        info.wShowWindow = sp.SW_HIDE
        with (folder / (name + ('-reload' if reload else '') + '.log')).open('wb') as log:
            processes.append(sp.Popen(cmd, cwd=tml, env=child_env, stdout=log, stderr=sp.STDOUT, stdin=sp.PIPE,
                                      startupinfo=info, creationflags=sp.CREATE_NO_WINDOW))

            lease.own(processes[-1])
            evidence.atomic(folder/'processes.json',json.dumps([p.pid for p in processes]))

    def stop_games():
        for p in processes:
            if p.poll() is None:
                p.kill()
            p.wait(timeout=10)
        processes.clear()

    phase, state, reason = 'build', 'ERROR', 'Missing result'
    try:
        for item in ('Common', 'Commands', 'Localization', 'agent/prompts'):
            shutil.copytree(ROOT / item, src / item)
        for item in ('build.txt', 'description.txt', MOD+'.cs', MOD+'.csproj'):
            shutil.copy2(ROOT / item, src)
        for f in TOOLS.glob('*.cs'):
            shutil.copy2(f, src / 'Common')
        digest=hashlib.sha256()
        for f in sorted(src.rglob('*')):
            if f.is_file():
                digest.update(f.relative_to(src).as_posix().encode())
                digest.update(f.read_bytes())
        report['sourceHash']=digest.hexdigest()
        with (folder / 'build.log').open('wb') as log:
            sp.run(['dotnet', 'build', src / (MOD+'.csproj'), f'-p:TmlInstallPath={tml}', '-p:DefineConstants=TPA_LIVE'],
                   cwd=ROOT, env=env, stdout=log, stderr=sp.STDOUT, timeout=120, check=True)
        phase = 'profile'
        package = server / 'Mods' / (MOD+'.tmod')
        report['sha256'] = hashlib.sha256(package.read_bytes()).hexdigest()
        (client / 'Mods').mkdir(parents=True)
        shutil.copy2(package, client / 'Mods')
        for profile, sub, name, ext in ((server, 'Worlds', args.world, 'wld'), (client, 'Players', args.player, 'plr')):
            if not name or Path(name).name != name or ':' in name:
                raise ValueError('Invalid save name')
            (profile / sub).mkdir(exist_ok=True)
            for suffix in (ext, 't'+ext):
                shutil.copy2(ROOT / '.local/tModLoader' / sub / f'{name}.{suffix}', profile / sub)
            (profile / 'Mods/enabled.json').write_text(json.dumps([MOD]))
        (client / 'config.json').write_text(json.dumps(dict(Language='zh-Hans', Fullscreen=False, DisplayWidth=800,
            DisplayHeight=600, UseRazerRGB=False, UseCorsairRGB=False, UseLogitechRGB=False, UseSteelSeriesRGB=False, LastLaunchedVersion=279, LastLaunchedTModLoaderVersion="2026.10.3.1", VolumeMusic=0, VolumeSound=0, VolumeAmbient=0, AutoSave=False)))
        evidence.atomic(folder/'manifest.json',json.dumps(report,ensure_ascii=False))
        (server / 'TPA').mkdir(exist_ok=True)
        (server / 'TPA/llm.json').write_text(json.dumps(
            dict(enabled=True,baseUrl='http://127.0.0.1:1',model='offline-fixture') if protocol else dict(enabled=online)))
        if hashlib.sha256((client/'Mods'/package.name).read_bytes()).hexdigest()!=report['sha256']:
            raise RuntimeError('Package copy mismatch')
        phase = 'startup'
        launch('server', server, '-server', '-world', server / f'Worlds/{args.world}.wld', '-noupnp',
               '-ip', '127.0.0.1', '-maxplayers', '2')
        deadline = time.monotonic() + args.timeout
        heartbeat=time.monotonic()
        size=-1
        while not (folder / 'done').exists():
            if (folder / 'stop').exists():
                raise KeyboardInterrupt
            if not reload and (folder/'restart').exists():
                phase='shutdown'
                server_process=processes[0]
                if server_process.wait(timeout=35)!=0:
                    raise RuntimeError('Dedicated server shutdown failed')
                stop_games()
                for side in diagnostics:
                    diagnostics[side]+=diagnostic_frames(tml, folder, side)
                reload=True
                phase='restart'
                with socket.socket() as sock:
                    sock.bind(('127.0.0.1',0))
                    port=str(sock.getsockname()[1])
                launch('server',server,'-server','-world',server/f'Worlds/{args.world}.wld','-noupnp','-ip','127.0.0.1','-maxplayers','2')
                heartbeat=time.monotonic()
                continue
            if any(p.poll() is not None for p in processes):
                raise RuntimeError('Game exited early '+str([p.poll() for p in processes]))
            if time.monotonic() > deadline:
                state, reason = 'TIMEOUT', 'Watchdog'
                break
            if len(processes)==1 and (folder/('ready-reload' if reload else 'ready')).exists() and own_listener(processes[0],port):
                phase = 'join'
                launch('client', client, '-join', '127.0.0.1', '-player', client / f'Players/{args.player}.plr')
            if (folder/'events.jsonl').exists():
                new_size=(folder/'events.jsonl').stat().st_size
                if new_size!=size:
                    size=new_size
                    heartbeat=time.monotonic()
                    phase='execution'
            if time.monotonic()-heartbeat>90:
                state,reason='TIMEOUT','No startup or server tick progress for 90s'
                break
            time.sleep(.25)
        if (folder / 'error.txt').exists():
            reason = (folder / 'error.txt').read_text('utf8')
    except KeyboardInterrupt:
        state, reason = 'SKIP', 'Stopped'
    except FileNotFoundError as exc:
        state, reason = 'BLOCKED', str(exc)
    except Exception as exc:
        reason = str(exc)
    finally:
        try:
            stop_games()
        finally:
            (folder/'active').unlink(missing_ok=True)
            for side in diagnostics:
                diagnostics[side]+=diagnostic_frames(tml,folder,side)
            lease.close()
    report.update(diagnostics=diagnostics,phase=phase,runState=('completed' if (folder/'done').exists() and not (folder/'error.txt').exists() else state),runReason=reason,
                  seconds=round((datetime.now()-start).total_seconds(),2))
    evidence.atomic(folder/'manifest.json',json.dumps(report,ensure_ascii=False))
    return publish(folder,report,cases,args.baseline)


def publish(folder,report,cases,baseline,rebuild=False):
    state,phase,reason=report.get('runState','ERROR'),report.get('phase','interrupted'),report.get('runReason','Missing result')
    if state=='completed': state='ERROR'
    start,online=report['start'],report['online']
    results = []
    missing=False
    for case in cases:
        path = folder / (case['id']+'.json')
        result = dict(status=state, reason=reason, phase=phase)
        if not path.exists():
            if missing:
                result.update(status='SKIP',reason='Run interrupted before scenario')
            missing=True
        else:
            try:
                result = read(path)
                if result['status'] not in ('PASS', 'FAIL', 'ERROR', 'SKIP', 'TIMEOUT', 'BLOCKED', 'INCONCLUSIVE'):
                    raise ValueError('Invalid result status')
            except (KeyError, ValueError, TypeError) as exc:
                result = dict(status='ERROR', reason=str(exc), phase='report')
                missing=True
        results.append(dict(case, **result))
    events = folder / 'events.jsonl'
    raw=evidence.records(events)
    client_rows=evidence.records(folder/'client-events.jsonl')
    report['truncated']=None in raw or None in client_rows
    traces=[e for e in raw if e]
    for r in results:
        trace = [e for e in traces if e['id'] == r['id']]
        evidence.validate(r,trace,[e for e in client_rows if e and e['id']==r['id']])
        if trace:
            r['input'] = next((e['data']['text'] for e in trace if e['kind']=='received'), None)
            r['ticks'] = None if r['id']=='disk-reload' else trace[-1]['tick'] - trace[0]['tick']
            r['before'] = next((e['data'] for e in trace if e['kind'] == 'before'), None)
    if (folder / 'ready').exists():
        report['terraria'] = (folder / 'ready').read_text('utf8')
    report.setdefault('diagnostics', {})
    for side in ('server', 'client'):
        log = folder / (side+'.log')
        if log.exists():
            report[side] = next((s for s in log.read_text('utf8', errors='replace').splitlines() if 'Starting tModLoader' in s or '泰拉瑞亚服务器' in s), None)
    report['summary'] = {s: sum(r['status'] == s for r in results) for s in sorted({r['status'] for r in results})}
    report.update(results=results)
    api=folder/'model.jsonl'
    if api.exists():
        calls=[json.loads(line) for line in api.read_text('utf8').splitlines() if line.endswith('}')]
        report['requests']=sum(row['state']=='start' for row in calls)
        report['denied']=sum(row['state']=='budget-denied' for row in calls)
    report.setdefault('seconds',None)
    summary=enrich(report,traces,folder,baseline)
    stem='recovered' if rebuild else 'report'
    evidence.atomic(folder/(stem+'.json'),json.dumps(report, ensure_ascii=False, indent=2))
    lines = [f"# LiveTest {start}", f"{report.get('sha256')} / {report['seconds']}s", 'Dedicated server + TCP client, ' + ('online' if online else 'offline'), str(report['summary']), '']
    lines.extend([f"Build {report['commit']} · {report.get('os','unknown')} · {report['world']} / {report['player']}",
                  f'Evidence: [events](events.jsonl) · [report]({stem}.json)', ''])
    lines.append(f"Model transport {report.get('transport','off')} · requests {report.get('requests',0)} · budget denied {report.get('denied',0)}")
    lines.extend(summary)
    for r in results:
        detail = r['reason'].splitlines()[0][:180] if r['reason'] else ''
        retry = {'model':'-Suite model -AllowOnline','protocol':'-Suite protocol','soak':'-Soak'}.get(r['suite'],'-Case '+r['id'])
        lines.append(f"- {r['status']} **{r['id']}** {r['phase']} {detail} · {r['entry']} {r.get('input', r['command'])} · {r['expect']} · ./scripts/live-test.ps1 {retry}")
        if r.get('after'):
            a = r['after']
            lines.append(f"  - {r.get('ticks') if r.get('ticks') is not None else 'cross-session'} ticks · ({a['tileX']:.1f}, {a['tileY']:.1f}) · {a['Activity']} · HP {a['life']}/{a['max']}")
        if r.get('replies'):
            lines.append('  - '+r['replies'].strip().replace('\n', ' / '))
    evidence.atomic(folder/(stem+'.md'),'\n'.join(lines))
    print('\n'.join(lines))
    return exit_code(results)


if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    for opt in ('suite', 'case', 'world', 'player'):
        parser.add_argument('--'+opt)
    parser.add_argument('--tml', type=Path, required=True)
    parser.add_argument('--timeout', type=int, required=True)
    parser.add_argument('--allow-online', action='store_true')
    parser.add_argument('--retry', action='store_true')
    parser.add_argument('--report', action='store_true')
    for option in ('reverse','new-only','list','stop'):
        parser.add_argument('--'+option,action='store_true')
    parser.add_argument('--baseline')
    parser.add_argument('--clean')
    parser.add_argument('--from-run')
    parser.add_argument('--recover')
    parser.add_argument('--max-requests',type=int,default=4)
    parser.add_argument('--max-cases',type=int,default=1)
    args = parser.parse_args()
    if args.clean:
        clean(args.clean)
        raise SystemExit(0)
    if args.recover:
        folder=run_folder(args.recover)
        lease=Job(BASE)
        try:
            manifest=read(folder/'manifest.json')
            if manifest.get('runId')!=folder.name: parser.error('Wrong run')
            raise SystemExit(publish(folder,manifest,read(folder/'cases.json'),None,True))
        finally:
            lease.close()
    if args.stop:
        active=list(BASE.glob('*/active'))
        if not active: parser.error('No active run')
        (max(active,key=lambda p:p.stat().st_mtime).parent/'stop').touch()
        raise SystemExit(0)
    if args.list:
        for c in catalog_rows():
            print(c['suite'],c['id'],c['expect'])
        raise SystemExit(0)
    if args.baseline:
        path=Path(args.baseline)
        if not path.is_file(): path=BASE/args.baseline/'report.json'
        args.baseline=read(path)
    tests = select(args)
    if args.new_only:
        if not args.baseline: parser.error('NewOnly requires Baseline')
        old={r['id'] for r in args.baseline['results']}
        tests=[t for t in tests if t['id'] not in old]
    if args.reverse:
        if any(t.get('requires') for t in tests): parser.error('Cannot reverse dependent cases')
        tests.reverse()
    tests.sort(key=lambda t:t['id']=='disk-reload')
    if tests:
        raise SystemExit(run(args, tests))
