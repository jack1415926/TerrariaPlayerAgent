import argparse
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


def select(args):
    catalog = read(TOOLS / 'cases.json')
    if args.report or args.retry:
        last = max(BASE.glob('*/report.json'), key=lambda p: p.stat().st_mtime)
        if args.report:
            print(last.with_suffix('.md').read_text('utf8'))
            return []
        args.case = ','.join(r['id'] for r in read(last)['results'] if r['status'] not in ('PASS', 'SKIP'))
        if not args.case:
            print('Nothing to retry')
            return []
    field = 'id' if args.case else 'suite'
    names = set((args.case or args.suite).split(','))
    if not args.case and names == {'all'}:
        return [c for c in catalog if c["suite"] != "model"]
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
    for i, line in enumerate(lines):
        match = re.match(r'([\w.]+Exception):', line)
        if not match:
            continue
        for frame in lines[i+1:i+10]:
            if not frame.startswith('   at '):
                break
            if frame.startswith('   at TerrariaPlayerAgent.'):
                frames.append(dict(exception=match[1], frame=frame.strip()))
                break
    return frames


def run(args, cases):
    online = model_enabled(args, cases)
    start = datetime.now()
    folder = BASE / (start.strftime('%Y%m%d-%H%M%S-') + uuid.uuid4().hex[:8])
    folder.mkdir(parents=True)
    print(folder, flush=True)
    src = folder / MOD
    server = src / '.local/tModLoader'
    client = folder / 'client'
    tml = args.tml.resolve()
    env = {k: v for k, v in os.environ.items() if not k.upper().startswith(('TPA_', 'DEEPSEEK_', 'OPENAI_'))}
    env.update(TPA_LIVE_DIR=str(folder), TPA_MP_TEST_CONTROLS='1')
    with socket.socket() as sock:
        sock.bind(('127.0.0.1', 0))
        port = str(sock.getsockname()[1])
    processes = []
    report = dict(online=online, start=start.isoformat(), os=platform.platform(), tml=str(tml), world=args.world, player=args.player,
                  commit=sp.check_output(['git', 'rev-parse', 'HEAD'], cwd=ROOT, text=True).strip())

    def launch(name, profile, *options):
        cmd = [tml / 'dotnet/dotnet.exe', 'tModLoader.dll', '-tmlsavedirectory', profile,
               '-port', port, '-lang', '7', '-tpatest', *options]
        child_env = env.copy()
        if name == 'server' and online:
            for key in ('TPA_API_KEY','TPA_API_BASE_URL','TPA_MODEL'):
                if key in os.environ:
                    child_env[key] = os.environ[key]
        info = sp.STARTUPINFO()
        info.dwFlags |= sp.STARTF_USESHOWWINDOW
        info.wShowWindow = sp.SW_HIDE
        with (folder / (name + '.log')).open('wb') as log:
            processes.append(sp.Popen(cmd, cwd=tml, env=child_env, stdout=log, stderr=sp.STDOUT, stdin=sp.PIPE,
                                      startupinfo=info, creationflags=sp.CREATE_NO_WINDOW))

    phase, state, reason = 'build', 'ERROR', 'Missing result'
    try:
        for item in ('Common', 'Commands', 'Localization', 'agent/prompts'):
            shutil.copytree(ROOT / item, src / item)
        for item in ('build.txt', 'description.txt', MOD+'.cs', MOD+'.csproj'):
            shutil.copy2(ROOT / item, src)
        for f in TOOLS.glob('*.cs'):
            shutil.copy2(f, src / 'Common')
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
        (folder / 'cases.json').write_text(json.dumps(cases), 'utf8')
        (server / 'TPA').mkdir(exist_ok=True)
        (server / 'TPA/llm.json').write_text(json.dumps(dict(enabled=online)))
        phase = 'startup'
        launch('server', server, '-server', '-world', server / f'Worlds/{args.world}.wld', '-noupnp',
               '-ip', '127.0.0.1', '-maxplayers', '2')
        deadline = time.monotonic() + args.timeout
        while not (folder / 'done').exists():
            if (folder / 'stop').exists():
                raise KeyboardInterrupt
            if any(p.poll() is not None for p in processes):
                raise RuntimeError('Game exited early, see logs')
            if time.monotonic() > deadline:
                state, reason = 'TIMEOUT', 'Watchdog'
                break
            if len(processes) == 1 and (folder / 'ready').exists():
                phase = 'join'
                launch('client', client, '-join', '127.0.0.1', '-player', client / f'Players/{args.player}.plr')
            if (folder / 'events.jsonl').exists():
                phase = 'execution'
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
        for p in processes:
            if p.poll() is None:
                p.kill()
            p.wait(timeout=10)
    results = []
    for case in cases:
        path = folder / (case['id']+'.json')
        result = dict(status=state, reason=reason, phase=phase)
        if path.exists():
            try:
                result = read(path)
                if result['status'] not in ('PASS', 'FAIL', 'ERROR', 'SKIP', 'TIMEOUT', 'BLOCKED', 'INCONCLUSIVE'):
                    raise ValueError('Invalid result status')
            except (KeyError, ValueError, TypeError) as exc:
                result = dict(status='ERROR', reason=str(exc), phase='report')
        results.append(dict(case, **result))
    events = folder / 'events.jsonl'
    traces = []
    if events.exists():
        for line in events.read_text('utf8', errors='replace').splitlines():
            try:
                traces.append(json.loads(line))
            except ValueError:
                report['truncated'] = True
    for r in results:
        trace = [e for e in traces if e['id'] == r['id']]
        if r['status'] == 'PASS' and not any(e['kind'] == 'result' and e['data']['status'] == 'PASS' for e in trace):
            r.update(status='ERROR', reason='No matching event evidence', phase='report')
        if trace:
            r['input'] = next((e['data']['text'] for e in trace if e['kind']=='received'), None)
            r['ticks'] = trace[-1]['tick'] - trace[0]['tick']
            r['before'] = next((e['data'] for e in trace if e['kind'] == 'before'), None)
    if (folder / 'ready').exists():
        report['terraria'] = (folder / 'ready').read_text('utf8')
    report['diagnostics'] = {}
    for side in ('server', 'client'):
        report['diagnostics'][side] = diagnostic_frames(tml, folder, side)
        log = folder / (side+'.log')
        if log.exists():
            report[side] = next((s for s in log.read_text('utf8', errors='replace').splitlines() if 'Starting tModLoader' in s or '泰拉瑞亚服务器' in s), None)
    report['summary'] = {s: sum(r['status'] == s for r in results) for s in sorted({r['status'] for r in results})}
    report.update(results=results, seconds=round((datetime.now()-start).total_seconds(), 2))
    (folder / 'report.json').write_text(json.dumps(report, ensure_ascii=False, indent=2), 'utf8')
    lines = [f"# LiveTest {start}", f"{report.get('sha256')} / {report['seconds']}s", 'Dedicated server + TCP client, ' + ('online' if online else 'offline'), str(report['summary']), '']
    lines.extend([f"Build {report['commit']} · {report['os']} · {args.world} / {args.player}",
                  'Evidence: [events](events.jsonl) · [report](report.json)', ''])
    for side, frames in report['diagnostics'].items():
        for frame in frames:
            lines.append(f"- {side} {frame['exception']} · {frame['frame']}")
    for r in results:
        detail = r['reason'].splitlines()[0][:180] if r['reason'] else ''
        retry = '-Suite model -AllowOnline' if r['suite']=='model' else '-Case '+r['id']
        lines.append(f"- {r['status']} **{r['id']}** {r['phase']} {detail} · {r['entry']} {r.get('input', r['command'])} · {r['expect']} · ./scripts/live-test.ps1 {retry}")
        if r.get('after'):
            a = r['after']
            lines.append(f"  - {r.get('ticks')} ticks · ({a['tileX']:.1f}, {a['tileY']:.1f}) · {a['Activity']} · HP {a['life']}/{a['max']}")
        if r.get('replies'):
            lines.append('  - '+r['replies'].strip().replace('\n', ' / '))
    (folder / 'report.md').write_text('\n'.join(lines), 'utf8')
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
    args = parser.parse_args()
    tests = select(args)
    if tests:
        raise SystemExit(run(args, tests))
