import argparse
import evidence
import mods
from analysis_report import (
    enrich, render_brief, reason_code, format_rerun_cmd,
    render_window, render_history, render_compare, hurt_source_counts,
    _proj_label, _npc_label, _buff_label, _build_slot_type_map, _build_entity_names, _normalize_phase
)
from lifecycle import Job
import hashlib
import json
import trace_io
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
VALID_ENTRIES = {'goal', 'message', 'panel', 'mention', 'named', 'private', 'action', 'edit'}
INTERACTION_KEYS = {'messages', 'clarifications', 'proposals', 'confirmations'}
VALID_HANDLERS = {
    'soak', 'sync', 'protocol', 'dialogue', 'motion', 'boss', 'battle', 'fishing',
    'physics', 'recovery', 'special', 'world', 'extended', 'mp2', 'core', 'interaction'
}
VALID_CONTRACT_KEYS = {
    'requireAttributedHit', 'requireReceipt', 'allowActiveGoal', 'requireCleanStop',
    *evidence.MOON_DEFAULTS, 'minBossKills', 'requireOriginalGoal', 'maxEnvDamageRatio', 'envDamageFloor',
    'minTravelPx', 'minPrimaryDamageRatio', 'consumeItem', 'gainItem', 'preserveBag',
    'requireVisitorMirror', 'requireVisitorPrivateSilence', 'requireVisitorDenied'
}
_BOOL_CONTRACT_KEYS = {
    'requireOriginalGoal',
    'requireAttributedHit', 'allowActiveGoal', 'requireCleanStop', 'preserveBag',
    'requireVisitorMirror', 'requireVisitorPrivateSilence'
}
CACHE_LIMIT = 5


def read(path):
    return json.loads(path.read_text('utf-8-sig'))


def is_slow(case):
    return case.get('limit') == 0 or case.get('limit', 0) >= 1500 or case.get('suite') == 'soak'


def validate_catalog_row(row, ids):
    key = row.get('id')
    if not isinstance(key, str) or not re.fullmatch('[a-z0-9-]+', key) or key in ids:
        raise ValueError('Duplicate or unsafe ID: ' + str(key))
    if row.get('requires') and row['requires'] not in ids:
        raise ValueError('Invalid dependency for ' + key + ': ' + str(row['requires']))
    for field in ('suite', 'command', 'expect', 'setup'):
        if not isinstance(row.get(field), str) or not row[field].strip():
            raise ValueError(f'Missing or empty {field} in {key}')
    if row.get('entry') not in VALID_ENTRIES:
        raise ValueError(f'Invalid entry in {key}: {row.get("entry")}')
    full = key in evidence.FULL_KILL_BOSSES
    if type(row.get('limit')) is not int or (row['limit'] != 0 if full else row['limit'] <= 0):
        raise ValueError(f'Invalid limit in {key}: {row.get("limit")}')
    if 'expectedInteraction' in row:
        exp = row['expectedInteraction']
        if not isinstance(exp, dict) or set(exp) != INTERACTION_KEYS or any(
                type(v) is not int or v < 0 for v in exp.values()):
            raise ValueError(f'Invalid expectedInteraction in {key}')
    if 'handler' in row and row['handler'] not in VALID_HANDLERS:
        raise ValueError(f'Invalid handler in {key}: {row["handler"]}')
    if 'contract' in row:
        c = row['contract']
        if not isinstance(c, dict) or not set(c) <= VALID_CONTRACT_KEYS:
            raise ValueError(f'Invalid contract keys in {key}')
        if key in evidence.NIGHT_MOONS:
            if (type(c.get('minBossKills')) is not int or c['minBossKills'] < 1
                    or not c.get('observationTicks') or not c.get('requireAttributedHit')
                    or c.keys() & {'minWave', 'minWavePoints', 'minFieldHits'}):
                raise ValueError(f'Invalid full-night boss requirement in {key}')
        elif 'minBossKills' in c:
            raise ValueError(f'Unexpected boss requirement in {key}')
        for k in c.keys() & evidence.MOON_DEFAULTS.keys():
            if key not in evidence.LONG_MOONS or type(c[k]) is not int or c[k] <= 0:
                raise ValueError(f'Invalid {k} in {key}')
        if key in evidence.LONG_MOONS and c.get('observationTicks', 0) >= row['limit']:
            raise ValueError(f'Moon observation exceeds limit in {key}')
        if full and not (c.get('requireOriginalGoal') and c.get('requireAttributedHit')):
            raise ValueError(f'Full kill requires original goal and attributed hit in {key}')
        for bk in _BOOL_CONTRACT_KEYS:
            if bk in c and type(c[bk]) is not bool:
                raise ValueError(f'Contract {bk} must be bool in {key}')
        if 'requireVisitorDenied' in c:
            rv = c['requireVisitorDenied']
            if type(rv) is not bool and not (type(rv) is int and rv >= 1):
                raise ValueError(f'Contract requireVisitorDenied must be bool or positive int in {key}')
        if 'minTravelPx' in c:
            mt = c['minTravelPx']
            if type(mt) not in (int, float) or mt <= 0:
                raise ValueError(f'Contract minTravelPx must be > 0 in {key}')
        if 'minPrimaryDamageRatio' in c:
            mr = c['minPrimaryDamageRatio']
            if type(mr) not in (int, float) or not (0 < mr <= 1):
                raise ValueError(f'Contract minPrimaryDamageRatio must be in (0, 1] in {key}')
        if 'maxEnvDamageRatio' in c and (type(c['maxEnvDamageRatio']) not in (int, float)
                                        or not 0 <= c['maxEnvDamageRatio'] <= 1):
            raise ValueError(f'Invalid environmental damage ratio in {key}')
        if 'envDamageFloor' in c and (type(c['envDamageFloor']) is not int or c['envDamageFloor'] < 0):
            raise ValueError(f'Invalid environmental damage allowance in {key}')
        if 'requireReceipt' in c:
            rr = c['requireReceipt']
            if isinstance(rr, str):
                if not rr.strip():
                    raise ValueError(f'Contract requireReceipt empty in {key}')
            elif isinstance(rr, list) and rr and all(isinstance(x, str) and x.strip() for x in rr):
                pass
            else:
                raise ValueError(f'Contract requireReceipt invalid in {key}')
        for ik in ('consumeItem', 'gainItem'):
            if ik in c:
                spec = c[ik]
                if (not isinstance(spec, dict) or type(spec.get('type')) is not int or spec['type'] <= 0 or
                        not any(k in spec for k in ('exact', 'minDelta')) or
                        any(k in spec and (type(spec[k]) is not int or spec[k] < 0) for k in ('exact', 'minDelta'))):
                    raise ValueError(f'Contract {ik} invalid in {key}')


def static_harness_checks(catalog):
    """Cross-check manifest handlers and contracts against C# LiveTest sources."""
    errors, warnings = [], []
    lt_path = TOOLS / 'LiveTest.cs'
    if lt_path.is_file():
        lt_src = lt_path.read_text('utf8', errors='replace')
        m = re.search(r'DispatchVerdict\([^)]*\)\s*=>\s*Handler switch\s*\{(.*?)\};', lt_src, flags=re.S)
        if m:
            cs_handlers = set(re.findall(r'"([a-z0-9]+)"\s*=>', m.group(1))) | {'interaction'}
            for row in catalog:
                h = row.get('handler')
                if h and h not in cs_handlers:
                    errors.append(f"Handler '{h}' in case '{row['id']}' not found in LiveTest.cs DispatchVerdict")
    mp2_src = (TOOLS / 'Mp2.cs').read_text('utf8', errors='replace') if (TOOLS / 'Mp2.cs').is_file() else ''
    mp2_obs_idx = mp2_src.find('ObserveMp2(')
    mp2_obs = mp2_src[mp2_obs_idx:] if mp2_obs_idx >= 0 else mp2_src
    boss_src = ''
    for fn in ('Boss.cs', 'BossFixture.cs'):
        fp = TOOLS / fn
        if fp.is_file():
            boss_src += fp.read_text('utf8', errors='replace') + '\n'
    for row in catalog:
        cid = row['id']
        if row['suite'] == 'mp2' and cid != 'mp2-late-join' and row.get('requires') != 'mp2-late-join':
            errors.append(f"mp2 case '{cid}' must declare requires='mp2-late-join'")
        rv = (row.get('contract') or {}).get('requireVisitorDenied')
        if rv:
            req_probes = 3 if rv is True else int(rv)
            block_m = re.search(rf'Id == "{re.escape(cid)}"(.*?)(?=\n        if \(Id == |\n        return false;|\Z)', mp2_obs, flags=re.S)
            if not block_m:
                errors.append(f"Contract requireVisitorDenied on '{cid}' has no matching handler block in Mp2.cs")
            else:
                dispatches = len(re.findall(r'\bSendVisitor\s*\(', block_m.group(1)))
                if dispatches < req_probes:
                    errors.append(f"Case '{cid}' requires {req_probes} visitor denied probes, but Mp2.cs only has {dispatches} SendVisitor() calls")
        if row.get('setup') == 'boss' and f'"{cid}"' not in boss_src:
            errors.append(f"Boss case '{cid}' is not explicitly referenced in BossFixture.cs/Boss.cs")
    return errors, warnings


def compile_check(tml):
    """Fast incremental C# compile verification for LiveTest sources without building a .tmod or launching tML."""
    out_root = BASE / '.compile-check'
    obj_dir = str((out_root / 'obj').resolve()) + os.sep
    bin_dir = str((out_root / 'bin').resolve()) + os.sep
    cmd = [
        'dotnet', 'build', str(ROOT / (MOD + '.csproj')),
        '-p:BuildMod=false', '-p:LiveTestCheck=true', '-p:DefineConstants=TPA_LIVE',
        f'-p:TmlInstallPath={Path(tml).resolve()}',
        f'-p:BaseIntermediateOutputPath={obj_dir}',
        f'-p:OutputPath={bin_dir}',
    ]
    t0 = time.monotonic()
    proc = sp.run(cmd, cwd=ROOT, capture_output=True, text=True, encoding='utf8', errors='replace', timeout=120)
    elapsed = round(time.monotonic() - t0, 2)
    lines = [ln.strip() for ln in (proc.stdout + '\n' + proc.stderr).splitlines() if ln.strip()]
    diag = [ln for ln in lines if ': error ' in ln or ': warning ' in ln]
    if proc.returncode != 0 and not diag:
        diag = lines[-10:]
    return proc.returncode == 0, elapsed, diag


def fixture_self_check(tml):
    """Run headless Gameplay.SelfCheck --suite fixtures against the compiled TPA_LIVE assembly."""
    dll = (BASE / '.compile-check' / 'bin' / (MOD + '.dll')).resolve()
    if not dll.is_file():
        return False, 0.0, [f'Missing compiled assembly: {dll}']
    env = os.environ.copy()
    env['TML_PATH'] = str(Path(tml).resolve())
    env['TPA_SELFCHECK_ASSEMBLY'] = str(dll)
    cmd = [
        'dotnet', 'run', '--project', str(ROOT / 'tools/Gameplay.SelfCheck/Gameplay.SelfCheck.csproj'),
        '-c', 'Release', '--', '--suite', 'fixtures'
    ]
    t0 = time.monotonic()
    proc = sp.run(cmd, cwd=ROOT, env=env, capture_output=True, text=True, encoding='utf8', errors='replace', timeout=120)
    elapsed = round(time.monotonic() - t0, 2)
    lines = [ln.strip() for ln in (proc.stdout + '\n' + proc.stderr).splitlines() if ln.strip()]
    return proc.returncode == 0, elapsed, lines[-12:]


def expand_repeats(cases, repeat):
    if repeat == 1:
        return list(cases)
    if repeat < 1:
        raise ValueError('repeat must be >= 1')
    blocked = [c['id'] for c in cases if c['id'] == 'disk-reload' or c['suite'] in ('soak', 'protocol')]
    if blocked:
        raise ValueError('Cannot use -Repeat > 1 with disk-reload/soak/protocol: ' + ', '.join(blocked))
    selected_ids = {c['id'] for c in cases}
    expanded = []
    bootstrap = [c for c in cases if c['id'] == 'mp2-late-join' and len(cases) > 1]
    body = [c for c in cases if c not in bootstrap]
    expanded.extend(bootstrap)
    for c in body:
        if c.get('requires') and c['requires'] in selected_ids and c['requires'] != 'mp2-late-join':
            continue
        dependents = [d for d in body if d.get('requires') == c['id']]
        for idx in range(1, repeat + 1):
            run_id = f"{c['id']}__r{idx}"
            expanded.append(dict(c, id=run_id, baseId=c['id'], repeatIndex=idx, repeatTotal=repeat))
            for dep in dependents:
                dep_run_id = f"{dep['id']}__r{idx}"
                expanded.append(dict(dep, id=dep_run_id, baseId=dep['id'], requires=run_id, repeatIndex=idx, repeatTotal=repeat))
    return expanded


def catalog_rows():
    rows=[row for path in sorted(TOOLS.glob('*.json')) for row in read(path)]
    ids=set()
    for row in rows:
        # Persist the resolved acceptance policy beside the package for C# and offline replay.
        if row['id'] in evidence.FULL_KILL_BOSSES:
            row['contract'] = {**evidence.KILL_DEFAULTS, **row.get('contract', {})}
        elif row['id'] == 'pumpkin-waves':
            row['contract'] = {**evidence.MOON_DEFAULTS, **row.get('contract', {})}
        validate_catalog_row(row, ids)
        ids.add(row['id'])
    return rows


def common_source_files():
    files = {}
    for item in ('Common', 'Commands', 'Localization', 'agent/prompts'):
        base_dir = ROOT / item
        if base_dir.is_dir():
            for f in base_dir.rglob('*'):
                if f.is_file():
                    files[f.relative_to(ROOT).as_posix()] = f
    for item in ('build.txt', 'description.txt', MOD + '.cs', MOD + '.csproj'):
        f = ROOT / item
        if f.is_file():
            files[item] = f
    return files


def source_files():
    files = common_source_files()
    for f in TOOLS.glob('*.cs'):
        files['Common/' + f.name] = f
    return files


def sync_build_staging(staging_dir, files):
    """Sync only changed files into the incremental build workspace so MSBuild/Roslyn reuses obj/."""
    staging = Path(staging_dir)
    staging.mkdir(parents=True, exist_ok=True)
    keep = set()
    for rel, src_path in files.items():
        dst = staging / rel
        keep.add(dst.resolve())
        raw = src_path.read_bytes()
        if dst.is_file():
            try:
                if dst.stat().st_size == len(raw) and dst.read_bytes() == raw:
                    continue
            except OSError:
                pass
        dst.parent.mkdir(parents=True, exist_ok=True)
        dst.write_bytes(raw)
    skip_roots = {(staging / d).resolve() for d in ('bin', 'obj', '.local')}
    for existing in list(staging.rglob('*')):
        if not existing.is_file():
            continue
        resolved = existing.resolve()
        if any(resolved == sr or sr in resolved.parents for sr in skip_roots):
            continue
        if resolved not in keep:
            existing.unlink(missing_ok=True)
    return staging


def validate_checkpoint_name(name, worlds_dir=None):
    if not name or not re.fullmatch(r'[A-Za-z0-9_.-]+', name) or name in ('.', '..') or '..' in name:
        raise ValueError('Invalid checkpoint world name (use letters, digits, _, -, . only): ' + str(name))
    target_root = Path(worlds_dir) if worlds_dir is not None else (ROOT / '.local/tModLoader/Worlds')
    for ext in ('.wld', '.twld'):
        if (target_root / (name + ext)).exists():
            raise ValueError(f'Checkpoint world already exists (refusing overwrite): {name}{ext}')
    return target_root


def promote_checkpoint_world(folder, source_world, target_name, cases, worlds_dir=None):
    """Verify reload-checked save integrity and atomically export an immutable world snapshot."""
    target_root = validate_checkpoint_name(target_name, worlds_dir=worlds_dir)
    case_id = cases[0]['id']
    case_json = folder / (case_id + '.json')
    if not case_json.is_file() or read(case_json).get('status') != 'PASS':
        return dict(name=target_name, verified=False, error='Case did not PASS; world checkpoint skipped')
    verified_path = folder / 'verified-checkpoint.json'
    expected_path = folder / 'expected-state'
    if not verified_path.is_file() or not expected_path.is_file():
        mismatch = (folder / 'checkpoint-mismatch.txt').read_text('utf8', errors='replace') if (folder / 'checkpoint-mismatch.txt').is_file() else 'missing verified-checkpoint.json'
        return dict(name=target_name, verified=False, error='Reload verification failed: ' + mismatch.strip()[:200])
    actual_text = verified_path.read_text('utf8')
    if actual_text != expected_path.read_text('utf8'):
        return dict(name=target_name, verified=False, error='verified-checkpoint.json differs from expected-state')
    src_dir = folder / MOD / '.local/tModLoader/Worlds'
    target_root.mkdir(parents=True, exist_ok=True)
    hashes = {}
    for ext, key in (('.wld', 'wldSha256'), ('.twld', 'twldSha256')):
        src = src_dir / (source_world + ext)
        if not src.is_file():
            return dict(name=target_name, verified=False, error=f'Missing saved file: {src.name}')
        dst = target_root / (target_name + ext)
        tmp = target_root / (target_name + ext + '.tmp')
        shutil.copy2(src, tmp)
        src_sha = hashlib.sha256(src.read_bytes()).hexdigest()
        tmp_sha = hashlib.sha256(tmp.read_bytes()).hexdigest()
        if src_sha != tmp_sha:
            tmp.unlink(missing_ok=True)
            return dict(name=target_name, verified=False, error=f'Copy hash mismatch for {ext}')
        os.replace(tmp, dst)
        hashes[key] = tmp_sha
    state_obj = json.loads(actual_text)
    sidecar = dict(
        name=target_name,
        sourceWorld=source_world,
        caseId=case_id,
        runId=folder.name,
        promotedAt=datetime.now().isoformat(),
        wldSha256=hashes['wldSha256'],
        twldSha256=hashes['twldSha256'],
        state=state_obj
    )
    evidence.atomic(target_root / (target_name + '.checkpoint.json'), json.dumps(sidecar, ensure_ascii=False, indent=2))
    return dict(name=target_name, verified=True, **hashes, state=state_obj)


def read_world_sidecar(world_name, worlds_dir=None):
    """Read and hash-verify <world>.checkpoint.json sidecar if present and matching the .wld file."""
    target_root = Path(worlds_dir) if worlds_dir is not None else (ROOT / '.local/tModLoader/Worlds')
    wld_path = target_root / (world_name + '.wld')
    meta_path = target_root / (world_name + '.checkpoint.json')
    if not wld_path.is_file() or not meta_path.is_file():
        return None
    try:
        meta = read(meta_path)
    except (OSError, ValueError):
        return None
    expected_sha = meta.get('wldSha256')
    if not expected_sha or not isinstance(meta.get('state'), dict):
        return None
    actual_sha = hashlib.sha256(wld_path.read_bytes()).hexdigest()
    if actual_sha != expected_sha:
        return None
    return meta


def check_world_progress_compat(case_id, state, difficulty='master'):
    """Fast local pre-flight mirror of LiveTest.WorldProgressCompatible using verified checkpoint sidecar."""
    if not isinstance(state, dict):
        return True, None
    hard = bool(state.get('hardMode'))
    crimson = bool(state.get('crimson'))
    master = str(difficulty).lower() == 'master' and state.get('GameMode', 2) == 2
    mech_any = any(bool(state.get(k)) for k in ('downedMechBoss1', 'downedMechBoss2', 'downedMechBoss3'))
    plant = bool(state.get('downedPlantBoss'))
    golem = bool(state.get('downedGolemBoss'))
    cultist = bool(state.get('downedAncientCultist'))
    apoc = bool(state.get('LunarApocalypseIsUp'))

    if case_id == 'boss-destroyer':
        if not master or not hard or crimson or mech_any:
            return False, 'requires Master Corruption Hardmode before the first mechanical boss'
        return True, None
    pillar_flags = {
        'boss-pillar-vortex': ('TowerActiveVortex', 'downedTowerVortex'),
        'boss-pillar-stardust': ('TowerActiveStardust', 'downedTowerStardust'),
        'boss-pillar-nebula': ('TowerActiveNebula', 'downedTowerNebula'),
        'boss-pillar-solar': ('TowerActiveSolar', 'downedTowerSolar'),
    }
    if case_id in pillar_flags:
        act_k, down_k = pillar_flags[case_id]
        ok = master and hard and plant and golem and cultist and apoc and bool(state.get(act_k)) and not bool(state.get(down_k))
        return (True, None) if ok else (False, f'World progress incompatible with {case_id} (apoc={apoc}, {act_k}={state.get(act_k)}, {down_k}={state.get(down_k)})')
    late_checks = {
        'boss-golem': (lambda: not bool(state.get('downedGolemBoss')), 'requires post-Plantera before Golem'),
        'boss-duke-long': (lambda: golem and not bool(state.get('downedFishron')), 'requires post-Golem before Duke Fishron'),
        'boss-empress': (lambda: golem and not bool(state.get('downedEmpressOfLight')), 'requires post-Golem before Empress of Light'),
        'boss-cultist': (lambda: golem and not cultist, 'requires post-Golem before Lunatic Cultist'),
        'boss-moon-lord': (lambda: golem and cultist and not bool(state.get('downedMoonlord')) and all(
            bool(state.get(k)) for k in ('downedTowerSolar', 'downedTowerVortex', 'downedTowerNebula', 'downedTowerStardust')),
            'requires all 4 Celestial Pillars downed before Moon Lord'),
    }
    if case_id in late_checks:
        fn, msg = late_checks[case_id]
        ok = master and hard and plant and fn()
        return (True, None) if ok else (False, f'World progress incompatible with {case_id} ({msg})')
    return True, None


def render_worlds(worlds_dir=None):
    """List local isolated worlds and verified checkpoint sidecar progression metadata."""
    target_root = Path(worlds_dir) if worlds_dir is not None else (ROOT / '.local/tModLoader/Worlds')
    lines = [
        f'# Local Worlds ({target_root})',
        '',
        '|World|twld|Sidecar|Mode / Evil|Downed Milestones|Active Pillars|wldSha12|',
        '|---|---|---|---|---|---|---|'
    ]
    if not target_root.is_dir():
        return '\n'.join(lines) + '\n'
    wlds = sorted(target_root.glob('*.wld'), key=lambda p: p.name.lower())
    for wld in wlds:
        name = wld.stem
        has_twld = (target_root / (name + '.twld')).is_file()
        meta = read_world_sidecar(name, worlds_dir=target_root)
        if not meta:
            raw_meta = target_root / (name + '.checkpoint.json')
            tag = 'stale-hash' if raw_meta.is_file() else 'manual'
            lines.append(f"|{name}|{'yes' if has_twld else 'no'}|{tag}|—|—|—|—|")
            continue
        st = meta['state']
        mode = {0: 'Classic', 1: 'Expert', 2: 'Master'}.get(st.get('GameMode'), str(st.get('GameMode')))
        evil = 'Crimson' if st.get('crimson') else 'Corrupt'
        hm = 'HM' if st.get('hardMode') else 'PreHM'
        milestones = [lbl for key, lbl in (
            ('downedPlantBoss', 'Plantera'), ('downedGolemBoss', 'Golem'), ('downedFishron', 'Duke'),
            ('downedEmpressOfLight', 'Empress'), ('downedAncientCultist', 'Cultist'),
            ('downedTowerVortex', 'Vortex'), ('downedTowerStardust', 'Stardust'),
            ('downedTowerNebula', 'Nebula'), ('downedTowerSolar', 'Solar'), ('downedMoonlord', 'MoonLord'),
        ) if st.get(key)]
        active_p = [lbl for key, lbl in (
            ('TowerActiveVortex', 'Vortex'), ('TowerActiveStardust', 'Stardust'),
            ('TowerActiveNebula', 'Nebula'), ('TowerActiveSolar', 'Solar'),
        ) if st.get(key)]
        lines.append(
            f"|{name}|{'yes' if has_twld else 'no'}|verified|{mode}/{hm}/{evil}|"
            f"{', '.join(milestones) or 'early'}|{', '.join(active_p) or '-'}|{meta['wldSha256'][:12]}|"
        )
    return '\n'.join(lines) + '\n'


def compute_source_hash(files=None):
    files = source_files() if files is None else files
    digest = hashlib.sha256()
    for rel in sorted(files):
        digest.update(rel.encode())
        digest.update(files[rel].read_bytes())
    return digest.hexdigest()


def tml_fingerprint(tml):
    resolved = Path(tml).resolve()
    digest = hashlib.sha256()
    digest.update(str(resolved).lower().encode())
    for name in ('tModLoader.dll', 'tMLMod.targets'):
        path = resolved / name
        if path.is_file():
            st = path.stat()
            digest.update(f'{name}:{st.st_size}:{st.st_mtime_ns}'.encode())
    return digest.hexdigest()


def cache_dir_for(base, source_hash, tml_fp):
    return Path(base) / '.cache' / f'{source_hash[:16]}-{tml_fp[:12]}'


def load_cached_tmod(cache_dir, source_hash, tml_fp):
    meta_path = cache_dir / 'meta.json'
    tmod_path = cache_dir / (MOD + '.tmod')
    if not meta_path.is_file() or not tmod_path.is_file():
        return None
    try:
        meta = read(meta_path)
    except (OSError, ValueError):
        return None
    if meta.get('sourceHash') != source_hash or meta.get('tmlFingerprint') != tml_fp:
        return None
    actual_sha = hashlib.sha256(tmod_path.read_bytes()).hexdigest()
    if actual_sha != meta.get('sha256'):
        return None
    try:
        os.utime(meta_path, None)
    except OSError:
        pass
    return tmod_path, actual_sha


def save_cached_tmod(cache_dir, tmod_path, build_log, source_hash, tml_fp, sha256, build_seconds, limit=CACHE_LIMIT):
    cache_root = cache_dir.parent
    cache_root.mkdir(parents=True, exist_ok=True)
    tmp_dir = cache_root / f'.tmp-{uuid.uuid4().hex[:8]}'
    tmp_dir.mkdir(parents=True)
    try:
        shutil.copy2(tmod_path, tmp_dir / (MOD + '.tmod'))
        if build_log.is_file():
            shutil.copy2(build_log, tmp_dir / 'build.log')
        meta = dict(sourceHash=source_hash, tmlFingerprint=tml_fp, sha256=sha256,
                    builtAt=datetime.now().isoformat(), buildSeconds=build_seconds)
        evidence.atomic(tmp_dir / 'meta.json', json.dumps(meta, ensure_ascii=False))
        if cache_dir.exists():
            shutil.rmtree(cache_dir, ignore_errors=True)
        for attempt in range(6):
            try:
                os.replace(tmp_dir, cache_dir)
                break
            except PermissionError:
                if attempt == 5:
                    raise
                time.sleep(0.12 * (attempt + 1))
    finally:
        if tmp_dir.exists():
            shutil.rmtree(tmp_dir, ignore_errors=True)
    entries = [d for d in cache_root.iterdir() if d.is_dir() and not d.name.startswith('.tmp-') and (d / 'meta.json').is_file()]
    entries.sort(key=lambda d: (d / 'meta.json').stat().st_mtime, reverse=True)
    for stale in entries[limit:]:
        shutil.rmtree(stale, ignore_errors=True)


_CHANGED_RULES = [
    (r'(?:BossTactics|Combat|MultiplayerAttackPolicy|MultiplayerTasks\.Survival|NativeYoyo|Battle\.cs)', {'combat', 'survival'}),
    (r'(?:TerrainRoute|GroundNavigation|LocalTerrain|FollowMovement|NativeDash|NativeGrapple|NativeMinecart|NativeMotion|Motion\.cs|Physics\.cs)', {'follow', 'mobility', 'movement'}),
    (r'(?:Exploration)', {'mobility'}),
    (r'(?:Growth)', {'growth', 'crafting'}),
    (r'(?:WorldEvents|SpecialTrigger|CritterCapture|Summon|Special\.cs)', {'special', 'event', 'boss'}),
    (r'(?:Fishing)', {'fishing'}),
    (r'(?:Chest|Warehouse|Backpack|SharedChest|MultiplayerInventory|MagicNetwork|MagicStorage)', {'storage'}),
    (r'(?:Crafting/|CraftBatch|Preparation)', {'crafting'}),
    (r'WorkApproach\.cs', {'construction', 'engineering', 'wiring', 'liquid', 'storage', 'shop'}),
    (r'(?:Construction/|Construction|WorldConstruction)', {'construction'}),
    (r'(?:Wiring|NativeWiring)', {'wiring'}),
    (r'(?:NativeLiquid)', {'liquid'}),
    (r'(?:Engineering|TemporaryFacilities)', {'engineering'}),
    (r'(?:NpcShop)', {'shop'}),
    (r'(?:Container)', {'container'}),
    (r'(?:SurvivalEquipment|NativeSurvival|Starting)', {'gear', 'survival', 'teleport'}),
    (r'(?:CompanionAppearance|CompanionRole|DisplaySync|AvatarPose|HeldItemWire)', {'sync', 'gear'}),
    (r'(?:MultiplayerProfile|FacilityMemory|Session\.cs|Checkpoint\.cs)', {'profile'}),
    (r'(?:MultiplayerTasks\.Assistance|MultiplayerTasks\.Autonomous)', {'assistance'}),
    (r'(?:Extended\.cs)', {'assistance', 'crafting', 'shop', 'container', 'teleport', 'engineering', 'harvest'}),
    (r'(?:Interaction|Clarification|ChestLanguage|Intent|Ambient|CompanionWorldQuery|CompanionSpeech|Dialogue\.cs)', {'dialogue', 'control'}),
    (r'(?:WoodCollection|SurfaceMining|NativeMining|ResourceTiles|Pickup)', {'harvest'}),
    (r'(?:Recovery\.cs)', {'fault', 'control', 'shop', 'container', 'teleport'}),
    (r'(?:WorkFixtures\.cs|WorkEvidence\.cs|WorldCases\.cs)', {'storage', 'crafting', 'construction', 'wiring', 'liquid', 'engineering'}),
    (r'(?:DemoPlayerSystem|MultiplayerProbe|MultiplayerTasks\.cs|MultiplayerTasks\.Behaviors|MultiplayerTasks\.Plans|MultiplayerTasks\.Skills|MultiplayerTasks\.WorldWork|LocalDecision|MultiplayerCompanion|WorldWorkOrder|LiveTest\.cs)',
     {'control', 'movement', 'combat', 'storage', 'dialogue', 'sync'}),
]
_BOSS_TACTIC_RE = re.compile(r'(?:BossTactics|CombatRisk|LocalCombat|CombatWeapon|NativeCombat)')
_PROTOCOL_RE = re.compile(r'(?:BuiltInAgent|AgentHostLease|MultiplayerAgentBridge|LiveHttp\.cs)')
_MP2_RE = re.compile(r'(?:CompanionDifficultyScaling|MultiplayerProbe|Mp2\.cs)')


def _git_changed_paths():
    out = sp.check_output(['git', 'status', '--porcelain'], cwd=ROOT, text=True, encoding='utf8', errors='replace')
    paths = []
    for line in out.splitlines():
        if len(line) < 4:
            continue
        raw = line[3:].strip()
        if ' -> ' in raw:
            raw = raw.split(' -> ', 1)[1]
        paths.append(raw.strip('"').replace('\\', '/'))
    return paths


def _git_diff_json_ids(rel_paths):
    json_paths = [p for p in rel_paths if p.startswith('tools/Gameplay.LiveTest/') and p.endswith('.json')]
    if not json_paths:
        return set()
    try:
        diff = sp.check_output(['git', 'diff', '--', *json_paths], cwd=ROOT, text=True, encoding='utf8', errors='replace')
    except sp.SubprocessError:
        return set()
    return set(re.findall(r'^\+.*?"id"\s*:\s*"([a-z0-9-]+)"', diff, flags=re.MULTILINE))


def changed_selection(catalog, changed_paths=None, json_ids=None):
    paths = _git_changed_paths() if changed_paths is None else [p.replace('\\', '/') for p in changed_paths]
    if not paths:
        return [], ['No uncommitted changes detected. Pass -Suite or -Case explicitly.']
    suites, case_ids, notes = set(), set(), []
    protocol_hit = False
    mp2_hit = False
    boss_tactic_hit = False
    catalog_by_id = {c['id']: c for c in catalog}
    if json_ids is None:
        json_ids = _git_diff_json_ids(paths)
    for cid in json_ids:
        if cid in catalog_by_id:
            if catalog_by_id[cid]['suite'] == 'protocol':
                protocol_hit = True
            elif catalog_by_id[cid]['suite'] == 'mp2':
                mp2_hit = True
            elif catalog_by_id[cid]['suite'] not in ('model', 'soak'):
                case_ids.add(cid)
    for path in paths:
        if not (path.startswith('Common/') or path.startswith('Commands/') or path.startswith('tools/Gameplay.LiveTest/')):
            continue
        if path.endswith(('/BossFixture.cs', '/Boss.cs')):
            case_ids.update(c['id'] for c in catalog if c['setup'] == 'boss')
            continue
        if _BOSS_TACTIC_RE.search(path):
            boss_tactic_hit = True
        if _PROTOCOL_RE.search(path):
            protocol_hit = True
        if _MP2_RE.search(path):
            mp2_hit = True
        for pattern, mapped in _CHANGED_RULES:
            if re.search(pattern, path):
                suites.update(mapped)
    selected = {c['id'] for c in catalog if c['suite'] in suites or c['id'] in case_ids}
    for case in reversed(catalog):
        if case['id'] in selected and case.get('requires'):
            selected.add(case['requires'])
    if boss_tactic_hit and not any(catalog_by_id[cid]['suite'] == 'boss-full' for cid in selected):
        notes.append('Boss/combat tactics changed; full-kill bosses are in -Suite boss-full (run targeted -Case boss-<id> -Brief as needed)')
    if protocol_hit:
        notes.append('Protocol/agent host files also changed; run separately: ./scripts/live-test.ps1 -Suite protocol')
    if mp2_hit:
        notes.append('Multiplayer probe/scaling files changed; run separately: ./scripts/live-test.ps1 -Suite mp2')
    if not selected and protocol_hit:
        return [c for c in catalog if c['suite'] == 'protocol'], notes
    if not selected and mp2_hit:
        return [c for c in catalog if c['suite'] == 'mp2'], notes
    return [c for c in catalog if c['id'] in selected], notes


def validate_environment(args, catalog=None):
    errors, warnings = [], []
    try:
        catalog = catalog_rows() if catalog is None else catalog
    except Exception as exc:
        return [f'Catalog error: {exc}'], warnings, {}
    tml = Path(args.tml).resolve()
    for req in (tml / 'tModLoader.dll', tml / 'tMLMod.targets', tml / 'dotnet/dotnet.exe'):
        if not req.is_file():
            errors.append(f'Missing tModLoader file: {req}')
    for sub, name, ext in (('Worlds', args.world, 'wld'), ('Players', args.player, 'plr')):
        if not name or Path(name).name != name or ':' in name:
            errors.append(f'Invalid {sub} save name: {name}')
            continue
        for suffix in (ext, 't' + ext):
            save_file = ROOT / '.local/tModLoader' / sub / f'{name}.{suffix}'
            if not save_file.is_file():
                errors.append(f'Missing save file: {save_file}')
    slow_ids = [c['id'] for c in catalog if is_slow(c)]
    suites = sorted({c['suite'] for c in catalog})
    extra_names = [n for n in (getattr(args, 'extra_mods', None) or '').split(',') if n.strip()]
    resolved_mods = []
    if extra_names:
        try:
            resolved_mods = mods.resolve_extra_mods(extra_names, tml, ROOT)
        except Exception as exc:
            errors.append(f'Extra mods error: {exc}')
    h_errs, h_warns = static_harness_checks(catalog)
    errors.extend(h_errs)
    warnings.extend(h_warns)
    sidecar = read_world_sidecar(args.world)
    if sidecar and getattr(args, 'case', None):
        for cid in (c.strip() for c in args.case.split(',') if c.strip()):
            ok_prog, why_prog = check_world_progress_compat(cid, sidecar['state'], difficulty=getattr(args, 'difficulty', 'master'))
            if not ok_prog:
                errors.append(f'World {args.world} sidecar pre-flight mismatch: {why_prog}')
    compile_info = None
    fixture_info = None
    if getattr(args, 'compile_check', False) and not errors:
        ok, elapsed, diag = compile_check(tml)
        compile_info = dict(ok=ok, seconds=elapsed, diagnostics=diag)
        if not ok:
            errors.append(f'LiveTest C# compile check failed ({elapsed}s): ' + ('; '.join(diag[:5]) or 'build error'))
        elif not getattr(args, 'skip_fixture_check', False):
            f_ok, f_elapsed, f_lines = fixture_self_check(tml)
            fixture_info = dict(ok=f_ok, seconds=f_elapsed, output=f_lines)
            if not f_ok:
                errors.append(f'LiveTest fixture self-check failed ({f_elapsed}s): ' + ('; '.join(f_lines[-4:]) or 'fixture error'))
    summary = dict(totalCases=len(catalog), suites=len(suites), slowCases=len(slow_ids),
                   world=args.world, player=args.player, tml=str(tml), extraMods=resolved_mods,
                   compileCheck=compile_info, fixtureCheck=fixture_info)
    return errors, warnings, summary


def diagnose(args):
    target = (run_folder(args.from_run) / 'report.json' if getattr(args, 'from_run', None)
              else max(BASE.glob('*/report.json'), key=lambda p: p.stat().st_mtime, default=None))
    if not target:
        raise ValueError('No completed report')
    folder = target.parent
    report = read(target)
    traces = [e for e in evidence.records(folder / 'events.jsonl') if e]
    if getattr(args, 'window', None) or getattr(args, 'around_injury', None) is not None or getattr(args, 'tail', None) is not None:
        cid = args.case.split(',')[0] if getattr(args, 'case', None) else None
        print(render_window(report, traces, case_id=cid, window=getattr(args, 'window', None),
                            around_injury=getattr(args, 'around_injury', None),
                            tail_seconds=getattr(args, 'tail', None)), end='')
        return 0
    client_rows = [e for e in evidence.records(folder / 'client-events.jsonl') if e]
    if getattr(args, 'baseline', None):
        bpath = Path(args.baseline)
        if not bpath.is_file():
            bpath = BASE / args.baseline / 'report.json'
        enrich(report, traces, folder, read(bpath))
    case_ids = args.case.split(',') if getattr(args, 'case', None) else None
    view = getattr(args, 'view', 'auto') or 'auto'
    print(render_brief(report, traces, client_rows, case_ids=case_ids, folder=folder, view=view), end='')
    return 0


def run_folder(name):
    if not re.fullmatch(r'[0-9]{8}-[0-9]{6}-[a-f0-9]{8}',name):
        raise ValueError('Use a run ID only')
    path=BASE/name
    if not path.is_dir() or path.resolve()!=path.absolute():
        raise ValueError('Run folder missing or redirected')
    return path


def prune_runs(keep=10):
    if keep < 0:
        raise ValueError('keep must be >= 0')
    lease = Job(BASE)
    cleaned, freed = 0, 0
    try:
        candidates = []
        for d in sorted(BASE.iterdir(), reverse=True):
            if not d.is_dir() or not re.fullmatch(r'[0-9]{8}-[0-9]{6}-[a-f0-9]{8}', d.name):
                continue
            if not (d / 'manifest.json').is_file() or not (d / 'report.json').is_file():
                continue
            try:
                if read(d / 'manifest.json').get('runId') != d.name:
                    continue
            except (OSError, ValueError):
                continue
            candidates.append(d)
        for folder in candidates[keep:]:
            removed_here = False
            for sub in ('bin', 'obj'):
                target = folder / MOD / sub
                if target.is_dir() and target.absolute() == target.resolve():
                    freed += sum(f.stat().st_size for f in target.rglob('*') if f.is_file())
                    shutil.rmtree(target)
                    removed_here = True
            if removed_here:
                cleaned += 1
    finally:
        lease.close()
    print(f'Pruned bin/obj from {cleaned} completed v2 runs (kept newest {keep}), freed {freed / (1024 * 1024):.1f} MB')
    return cleaned, freed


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
    rerun_failed = getattr(args, 'rerun_failed', None)
    if rerun_failed:
        args.retry = True
        if rerun_failed.lower() != 'latest':
            args.from_run = rerun_failed
    if args.report or args.retry:
        last = (run_folder(args.from_run)/'report.json' if getattr(args,'from_run',None)
                else max(BASE.glob('*/report.json'),key=lambda p:p.stat().st_mtime,default=None))
        if not last: raise ValueError('No completed report')
        if args.report:
            print(last.with_suffix('.md').read_text('utf8'))
            return []
        history=read(last)
        failed_ids = list(dict.fromkeys((r.get('baseId') or r['id']) for r in history['results'] if r['status'] not in ('PASS','SKIP')))
        args.case = ','.join(failed_ids)
        if not getattr(args,'baseline',None): args.baseline=history
        if args.case and any(r.get('suite')=='protocol' for r in history['results']):
            args.suite='protocol'
            args.case=None
            return [c for c in catalog if c['suite']=='protocol']
        if not args.case:
            print('Nothing to retry')
            return []
    if getattr(args, 'changed', False) and not args.case:
        selected_cases, notes = changed_selection(catalog)
        for note in notes:
            print('Note:', note)
        if getattr(args, 'fast', False):
            selected_cases = [c for c in selected_cases if not is_slow(c)]
        return selected_cases
    field = 'id' if args.case else 'suite'
    names = set((args.case or args.suite).split(','))
    if not args.case and names == {'model'} and getattr(args, 'max_cases', 1) == 1:
        return [c for c in catalog if c['id'] == 'model-take']
    if not args.case and names == {'all'}:
        chosen = [c for c in catalog if c["suite"] not in ("model","soak","protocol","mp2")]
        return [c for c in chosen if not (getattr(args, 'fast', False) and is_slow(c))]
    unknown = names - {c[field] for c in catalog}
    if unknown:
        raise ValueError(unknown)
    selected = {c['id'] for c in catalog if c[field] in names}
    if not args.case and getattr(args, 'fast', False):
        selected = {c['id'] for c in catalog if c['id'] in selected and not is_slow(c)}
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


def boss_heartbeat(path, offset, full_ids):
    """Read only new complete records. Short observation cases also emit boss-state."""
    with path.open('rb') as stream:
        stream.seek(offset)
        fresh = False
        for line in stream:
            if not line.endswith(b'\n'):
                break
            offset += len(line)
            if b'"boss-state"' in line:
                event = json.loads(line)
                if event.get('kind') == 'boss-state' and event.get('id') in full_ids:
                    fresh = True
    return offset, fresh


def run(args, cases):
    online = model_enabled(args, cases)
    protocol = any(c['suite']=='protocol' for c in cases)
    mp2 = any(c['suite']=='mp2' for c in cases)
    if protocol and (args.suite!='protocol' or [c['id'] for c in cases]!=['protocol-late','protocol-take','protocol-limit']):
        raise ValueError('Offline fixture requires the complete ordered -Suite protocol')
    if mp2 and any(c['suite']!='mp2' for c in cases):
        raise ValueError('Run mp2 dual-client suite separately (-Suite mp2)')
    if any(c['suite']=='soak' for c in cases) and len(cases)!=1:
        raise ValueError('Run stability separately')
    if online and not (1<=len(cases)<=args.max_cases<=20 and 1<=args.max_requests<=50):
        raise ValueError('Invalid online budget')
    checkpoint_world = getattr(args, 'checkpoint_world', None)
    if checkpoint_world:
        if len(cases) != 1 or cases[0]['id'] == 'disk-reload':
            raise ValueError('CheckpointWorld requires a single non-disk-reload case')
        validate_checkpoint_name(checkpoint_world)
    # 0.01s local pre-flight using hash-verified checkpoint sidecar (avoids 25s tML boot on wrong world).
    sidecar = read_world_sidecar(args.world)
    if sidecar and cases:
        incompat = []
        for c in cases:
            ok_p, why_p = check_world_progress_compat(c.get('baseId') or c['id'], sidecar['state'],
                                                      difficulty=getattr(args, 'difficulty', 'master'))
            if not ok_p:
                incompat.append((c['id'], why_p))
        if len(incompat) == len(cases):
            raise ValueError(f"Pre-flight world mismatch on '{args.world}' (verified sidecar): " +
                             '; '.join(f"{cid}: {why}" for cid, why in incompat[:3]))
    start = datetime.now()
    wait_lock = max(0, int(getattr(args, 'wait_lock', 0) or 0))
    lease = Job(BASE, wait_seconds=wait_lock, metadata=dict(
        cases=[c['id'] for c in cases][:12], totalCases=len(cases), startedAt=start.isoformat()))
    folder = BASE / (start.strftime('%Y%m%d-%H%M%S-') + uuid.uuid4().hex[:8])
    folder.mkdir(parents=True)
    lease.set_metadata(outDir=folder.name)
    args.last_run = folder.name
    print(folder, flush=True)
    (folder/'active').touch()
    src = folder / MOD
    server = src / '.local/tModLoader'
    client = folder / 'client'
    client2 = folder / 'client2'
    tml = args.tml.resolve()
    env = {k: v for k, v in os.environ.items() if not k.upper().startswith(('TPA_', 'DEEPSEEK_', 'OPENAI_'))}
    env.update(TPA_LIVE_DIR=str(folder), TPA_MP_TEST_CONTROLS='1')
    if checkpoint_world:
        env['TPA_LIVE_CHECKPOINT'] = '1'
    if getattr(args, 'fail_fast', False):
        env['TPA_LIVE_FAIL_FAST'] = '1'
    difficulty = (getattr(args, 'difficulty', None) or 'master').lower()
    env['TPA_LIVE_DIFFICULTY'] = difficulty
    env['TPA_LIVE_MAX_REQUESTS']=str(args.max_requests if online else 2 if protocol else 0)
    env['TPA_LIVE_TRANSPORT']='online' if online else 'fixture' if protocol else 'off'
    with socket.socket() as sock:
        sock.bind(('127.0.0.1', 0))
        port = str(sock.getsockname()[1])
    processes = []
    report = dict(online=online, mp2=mp2, difficulty=difficulty, start=start.isoformat(), os=platform.platform(), tml=str(tml), world=args.world, player=args.player,
                  commit=sp.check_output(['git', 'rev-parse', 'HEAD'], cwd=ROOT, text=True).strip())
    extra_names = [n for n in (getattr(args, 'extra_mods', None) or '').split(',') if n.strip()]
    extra_mods = mods.resolve_extra_mods(extra_names, tml, ROOT) if extra_names else []
    report['extraMods'] = [dict(name=m['name'], version=m['version'], tmlVersion=m['tmlVersion'], sha256=m['sha256'], autoDep=m['autoDep']) for m in extra_mods]

    report['runId']=folder.name
    report['transport']=env['TPA_LIVE_TRANSPORT']
    report['requestLimit']=int(env['TPA_LIVE_MAX_REQUESTS'])
    report['catalogIds']=[c['id'] for c in catalog_rows()]
    report['gitStatus']=sp.check_output(['git','status','--short'],cwd=ROOT,text=True,encoding='utf8',errors='replace').splitlines()
    evidence.atomic(folder/'cases.json',json.dumps(cases,ensure_ascii=False))
    evidence.atomic(folder/'manifest.json',json.dumps(report,ensure_ascii=False))
    reload=False
    diagnostics={'server':[],'client':[]}
    boot_retries_max = max(0, int(getattr(args, 'boot_retries', 1)))
    boot_retries_used = 0
    boot_retry_reasons = []
    timings = dict(compile=0.0, boot=None, run=None, report=None)

    def archive_log(name, attempt):
        src_log = folder / (name + '.log')
        if src_log.is_file():
            try:
                shutil.copy2(src_log, folder / f'{name}-boot-attempt{attempt}.log')
            except OSError:
                pass

    def launch(name, profile, *options, extra_env=None):
        cmd = [tml / 'dotnet/dotnet.exe', 'tModLoader.dll', '-tmlsavedirectory', profile,
               '-port', port, '-lang', '7', '-tpatest', *options]
        child_env = env.copy()
        if extra_env:
            child_env.update(extra_env)
        if reload: child_env['TPA_LIVE_RELOAD']='1'
        if name == 'server' and online:
            for key in ('TPA_API_KEY','TPA_API_BASE_URL','TPA_MODEL'):
                if key in os.environ:
                    child_env[key] = os.environ[key]
        info = sp.STARTUPINFO()
        info.dwFlags |= sp.STARTF_USESHOWWINDOW
        info.wShowWindow = sp.SW_HIDE
        with (folder / (name + ('-reload' if reload else '') + '.log')).open('wb') as log:
            proc = sp.Popen(cmd, cwd=tml, env=child_env, stdout=log, stderr=sp.STDOUT, stdin=sp.PIPE,
                            startupinfo=info, creationflags=sp.CREATE_NO_WINDOW)
            processes.append(proc)
            lease.own(proc)
            evidence.atomic(folder/'processes.json',json.dumps([p.pid for p in processes]))
            return proc

    def stop_one(proc):
        if proc in processes:
            processes.remove(proc)
        if proc.poll() is None:
            proc.kill()
        proc.wait(timeout=10)

    def stop_games():
        for p in processes:
            if p.poll() is None:
                p.kill()
            p.wait(timeout=10)
        processes.clear()

    phase, state, reason = 'build', 'ERROR', 'Missing result'
    boot_t0 = None
    run_t0 = None
    try:
        files = source_files()
        source_hash = compute_source_hash(files)
        report['sourceHash'] = source_hash
        report['commonHash'] = compute_source_hash(common_source_files())
        tml_fp = tml_fingerprint(tml)
        cache_dir = cache_dir_for(BASE, source_hash, tml_fp)
        cached = None if getattr(args, 'no_cache', False) else load_cached_tmod(cache_dir, source_hash, tml_fp)
        package = server / 'Mods' / (MOD + '.tmod')
        package.parent.mkdir(parents=True, exist_ok=True)
        if cached:
            cached_tmod, cached_sha = cached
            shutil.copy2(cached_tmod, package)
            report['sha256'] = cached_sha
            report['buildCached'] = True
            report['buildSeconds'] = 0.0
            timings['compile'] = 0.0
            (folder / 'build.log').write_text(f'Cached build hit: {source_hash}\nsha256: {cached_sha}\n', 'utf8')
        else:
            staging = sync_build_staging(BASE / '.build-staging' / MOD, files)
            staged_pkg = staging / '.local/tModLoader/Mods' / (MOD + '.tmod')
            build_t0 = time.monotonic()
            with (folder / 'build.log').open('wb') as log:
                sp.run(['dotnet', 'build', staging / (MOD + '.csproj'), f'-p:TmlInstallPath={tml}', '-p:DefineConstants=TPA_LIVE'],
                       cwd=ROOT, env=env, stdout=log, stderr=sp.STDOUT, timeout=120, check=True)
            shutil.copy2(staged_pkg, package)
            report['buildCached'] = False
            report['buildSeconds'] = round(time.monotonic() - build_t0, 2)
            timings['compile'] = report['buildSeconds']
            report['sha256'] = hashlib.sha256(package.read_bytes()).hexdigest()
            try:
                save_cached_tmod(cache_dir, package, folder / 'build.log', source_hash, tml_fp, report['sha256'], report['buildSeconds'])
            except OSError as exc:
                report['cacheWarning'] = str(exc)
        phase = 'profile'
        (client / 'Mods').mkdir(parents=True)
        shutil.copy2(package, client / 'Mods')
        enabled_mods = [MOD, *(m['name'] for m in extra_mods)]
        for extra in extra_mods:
            extra_src = Path(extra['path'])
            for target_mods in (server / 'Mods', client / 'Mods'):
                dst = target_mods / (extra['name'] + '.tmod')
                shutil.copy2(extra_src, dst)
                if hashlib.sha256(dst.read_bytes()).hexdigest() != extra['sha256']:
                    raise RuntimeError('Extra mod copy mismatch: ' + extra['name'])
        for profile, sub, name, ext in ((server, 'Worlds', args.world, 'wld'), (client, 'Players', args.player, 'plr')):
            if not name or Path(name).name != name or ':' in name:
                raise ValueError('Invalid save name')
            (profile / sub).mkdir(exist_ok=True)
            for suffix in (ext, 't'+ext):
                shutil.copy2(ROOT / '.local/tModLoader' / sub / f'{name}.{suffix}', profile / sub)
            (profile / 'Mods/enabled.json').write_text(json.dumps(enabled_mods))
        client_cfg = json.dumps(dict(Language='zh-Hans', Fullscreen=False, DisplayWidth=800,
            DisplayHeight=600, UseRazerRGB=False, UseCorsairRGB=False, UseLogitechRGB=False, UseSteelSeriesRGB=False, LastLaunchedVersion=279, LastLaunchedTModLoaderVersion="2026.10.3.1", VolumeMusic=0, VolumeSound=0, VolumeAmbient=0, AutoSave=False))
        (client / 'config.json').write_text(client_cfg)
        if mp2:
            (client2 / 'Mods').mkdir(parents=True)
            shutil.copy2(package, client2 / 'Mods')
            for extra in extra_mods:
                dst = client2 / 'Mods' / (extra['name'] + '.tmod')
                shutil.copy2(Path(extra['path']), dst)
                if hashlib.sha256(dst.read_bytes()).hexdigest() != extra['sha256']:
                    raise RuntimeError('Visitor extra mod copy mismatch: ' + extra['name'])
            (client2 / 'Players').mkdir(exist_ok=True)
            for suffix in ('plr', 'tplr'):
                shutil.copy2(ROOT / '.local/tModLoader/Players' / f'{args.player}.{suffix}', client2 / 'Players')
            (client2 / 'Mods/enabled.json').write_text(json.dumps(enabled_mods))
            (client2 / 'config.json').write_text(client_cfg)
            if hashlib.sha256((client2 / 'Mods' / package.name).read_bytes()).hexdigest() != report['sha256']:
                raise RuntimeError('Visitor package copy mismatch')
        evidence.atomic(folder/'manifest.json',json.dumps(report,ensure_ascii=False))
        (server / 'TPA').mkdir(exist_ok=True)
        (server / 'TPA/llm.json').write_text(json.dumps(
            dict(enabled=True,baseUrl='http://127.0.0.1:1',model='offline-fixture') if protocol else dict(enabled=online)))
        if hashlib.sha256((client/'Mods'/package.name).read_bytes()).hexdigest()!=report['sha256']:
            raise RuntimeError('Package copy mismatch')
        phase = 'startup'
        boot_t0 = time.monotonic()
        max_players = '4' if mp2 else '2'
        launch('server', server, '-server', '-world', server / f'Worlds/{args.world}.wld', '-noupnp',
               '-ip', '127.0.0.1', '-maxplayers', max_players)
        full_ids = {c['id'] for c in cases if c.get('baseId', c['id']) in evidence.FULL_KILL_BOSSES}
        offset = 0
        deadline = time.monotonic() + args.timeout
        heartbeat=time.monotonic()
        size=-1
        visitor_started = False
        exec_started = False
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
                launch('server',server,'-server','-world',server/f'Worlds/{args.world}.wld','-noupnp','-ip','127.0.0.1','-maxplayers',max_players)
                heartbeat=time.monotonic()
                continue
            if any(p.poll() is not None for p in processes):
                if (not exec_started and not reload and boot_retries_used < boot_retries_max
                        and not (folder/'events.jsonl').exists()):
                    if len(processes) == 2 and processes[0].poll() is None and processes[1].poll() is not None:
                        boot_retries_used += 1
                        boot_retry_reasons.append(f'client exited early ({processes[1].poll()}) during {phase}')
                        archive_log('client', boot_retries_used)
                        stop_one(processes[1])
                        launch('client', client, '-join', '127.0.0.1', '-player', client / f'Players/{args.player}.plr')
                        heartbeat = time.monotonic()
                        continue
                    if processes[0].poll() is not None:
                        boot_retries_used += 1
                        boot_retry_reasons.append(f'server exited early ({processes[0].poll()}) during {phase}')
                        archive_log('server', boot_retries_used)
                        stop_games()
                        visitor_started = False
                        (folder / 'ready-visitor').unlink(missing_ok=True)
                        (folder / 'ready').unlink(missing_ok=True)
                        with socket.socket() as sock:
                            sock.bind(('127.0.0.1', 0))
                            port = str(sock.getsockname()[1])
                        phase = 'startup'
                        launch('server', server, '-server', '-world', server / f'Worlds/{args.world}.wld', '-noupnp',
                               '-ip', '127.0.0.1', '-maxplayers', max_players)
                        heartbeat = time.monotonic()
                        continue
                exits = {label: p.poll() for label, p in zip(('server', 'client', 'client2'), processes) if p.poll() is not None}
                report['earlyExits'] = exits
                raise RuntimeError('Game exited early '+str(exits))
            if len(processes)==1 and (folder/('ready-reload' if reload else 'ready')).exists() and own_listener(processes[0],port):
                if not reload:
                    timings['serverReady'] = round(time.monotonic() - boot_t0, 2)
                phase = 'join'
                launch('client', client, '-join', '127.0.0.1', '-player', client / f'Players/{args.player}.plr')
                heartbeat = time.monotonic()
            if mp2 and not visitor_started and len(processes)==2 and (folder/'ready-visitor').exists() and own_listener(processes[0],port):
                visitor_started = True
                phase = 'join-visitor'
                launch('client2', client2, '-join', '127.0.0.1', '-player', client2 / f'Players/{args.player}.plr',
                       extra_env={'TPA_LIVE_CLIENT': 'visitor'})
                heartbeat = time.monotonic()
            if (folder/'events.jsonl').exists():
                new_size=(folder/'events.jsonl').stat().st_size
                if new_size!=size:
                    if full_ids:
                        offset, fresh = boss_heartbeat(folder/'events.jsonl', offset, full_ids)
                        if fresh:
                            client_log = folder/'client-events.jsonl'
                            if client_log.exists() and time.time() - client_log.stat().st_mtime > 90:
                                state, reason = 'TIMEOUT', 'No client mirror progress for 90s'
                                break
                            deadline = time.monotonic() + args.timeout
                    size=new_size
                    heartbeat=time.monotonic()
                    if not exec_started and new_size > 0:
                        exec_started = True
                        now_m = time.monotonic()
                        timings['boot'] = round(now_m - boot_t0, 2)
                        if 'serverReady' in timings:
                            timings['join'] = round(timings['boot'] - timings['serverReady'], 2)
                        run_t0 = now_m
                    phase='execution'
            if time.monotonic() > deadline:
                state, reason = 'TIMEOUT', 'Watchdog'
                break
            stall_s = time.monotonic() - heartbeat
            # A slow mod load may still be reporting progress. Keep the hard 90s boot watchdog.
            if (not exec_started and not reload and 60 < stall_s <= 90 and boot_retries_used < boot_retries_max
                    and not (folder/'events.jsonl').exists()):
                boot_log = folder / ('client.log' if phase == 'join' else 'server.log')
                if stall_s < 80 and boot_log.exists() and time.time() - boot_log.stat().st_mtime < 10:
                    time.sleep(.25)
                    continue
                if phase == 'join' and len(processes) >= 2 and processes[0].poll() is None:
                    boot_retries_used += 1
                    boot_retry_reasons.append('client boot/join timeout (>60s)')
                    archive_log('client', boot_retries_used)
                    stop_one(processes[1])
                    launch('client', client, '-join', '127.0.0.1', '-player', client / f'Players/{args.player}.plr')
                    heartbeat = time.monotonic()
                    continue
                if phase == 'startup':
                    boot_retries_used += 1
                    boot_retry_reasons.append('server startup timeout (>60s)')
                    archive_log('server', boot_retries_used)
                    stop_games()
                    (folder / 'ready').unlink(missing_ok=True)
                    with socket.socket() as sock:
                        sock.bind(('127.0.0.1', 0))
                        port = str(sock.getsockname()[1])
                    launch('server', server, '-server', '-world', server / f'Worlds/{args.world}.wld', '-noupnp',
                           '-ip', '127.0.0.1', '-maxplayers', max_players)
                    heartbeat = time.monotonic()
                    continue
            if stall_s > 90:
                if not exec_started:
                    state, reason = 'TIMEOUT', f'Boot stall in {phase} (>90s, retries={boot_retries_used})'
                else:
                    state, reason = 'TIMEOUT', 'No startup or server tick progress for 90s'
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
        now_m = time.monotonic()
        if run_t0 is not None:
            timings['run'] = round(now_m - run_t0, 2)
        elif boot_t0 is not None and timings['boot'] is None:
            timings['boot'] = round(now_m - boot_t0, 2)
        try:
            stop_games()
        finally:
            (folder/'active').unlink(missing_ok=True)
            for side in diagnostics:
                diagnostics[side]+=diagnostic_frames(tml,folder,side)
            lease.close()
    if not getattr(args, 'no_compress', False) and (folder/'done').exists() and not (folder/'error.txt').exists():
        try:
            report['traceBytesSaved'] = trace_io.compress(folder)
        except OSError as exc:
            report['compressionWarning'] = str(exc)
    checkpoint_failed = False
    if checkpoint_world and (folder/'done').exists() and not (folder/'error.txt').exists():
        cp_info = promote_checkpoint_world(folder, args.world, checkpoint_world, cases)
        report['checkpointWorld'] = cp_info
        case_json = folder / (cases[0]['id'] + '.json')
        if case_json.is_file() and read(case_json).get('status') == 'PASS' and not cp_info.get('verified'):
            checkpoint_failed = True
            state, reason = 'ERROR', 'Checkpoint verification failed: ' + str(cp_info.get('error', 'unknown'))
    report.update(diagnostics=diagnostics,phase=phase,runState=('ERROR' if checkpoint_failed else 'completed' if (folder/'done').exists() and not (folder/'error.txt').exists() else state),runReason=reason,
                  bootRetries=boot_retries_used,bootRetryReasons=boot_retry_reasons,timings=timings,
                  seconds=round((datetime.now()-start).total_seconds(),2))
    evidence.atomic(folder/'manifest.json',json.dumps(report,ensure_ascii=False))
    code = publish(folder,report,cases,args.baseline,brief=getattr(args,'brief',False),view=getattr(args,'view','auto'))
    return 2 if checkpoint_failed else code


def publish(folder,report,cases,baseline,rebuild=False,brief=False,view='auto'):
    rep_t0 = time.monotonic()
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
    visitor_rows=evidence.records(folder/'client2-events.jsonl')
    report['truncated']=None in raw or None in client_rows or None in visitor_rows
    traces=[e for e in raw if e]
    for r in results:
        trace = [e for e in traces if e['id'] == r['id']]
        evidence.validate(r,trace,[e for e in client_rows if e and e['id']==r['id']],
                          visitor=[e for e in visitor_rows if e and e['id']==r['id']])
        if trace:
            r['input'] = next((e['data']['text'] for e in trace if e['kind']=='received'), None)
            r['ticks'] = None if (r.get('baseId') or r['id'])=='disk-reload' else trace[-1]['tick'] - trace[0]['tick']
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
    if isinstance(report.get('timings'), dict):
        report['timings']['report'] = round(time.monotonic() - rep_t0, 2)
    stem='recovered' if rebuild else 'report'
    brief_stem = 'recovered-brief' if rebuild else 'brief'
    evidence.atomic(folder/(stem+'.json'),json.dumps(report, ensure_ascii=False, indent=2))
    build_tag = 'cached' if report.get('buildCached') else (f"build {report['buildSeconds']}s" if report.get('buildSeconds') is not None else 'build n/a')
    src_tag = f" · src={(report.get('sourceHash') or '')[:12]}" if report.get('sourceHash') else ''
    lines = [f"# LiveTest {start}", f"{report.get('sha256')} / {report['seconds']}s ({build_tag}){src_tag}", 'Dedicated server + TCP client, ' + ('online' if online else 'offline'), str(report['summary']), '']
    if isinstance(report.get('timings'), dict):
        t = report['timings']
        t_parts = [f"{k}={t[k]}s" for k in ('compile', 'boot', 'run', 'report') if t.get(k) is not None]
        if report.get('bootRetries'):
            t_parts.append(f"bootRetries={report['bootRetries']}")
        if t_parts:
            lines.append('Timings: ' + ' · '.join(t_parts))
    lines.extend([f"Build {report['commit']} · {report.get('os','unknown')} · {report['world']} / {report['player']} · difficulty={report.get('difficulty','master')}",
                  f'Evidence: [brief]({brief_stem}.md) · [events]({trace_io.trace_path(events).name}) · [report]({stem}.json)', ''])
    lines.append(f"Model transport {report.get('transport','off')} · requests {report.get('requests',0)} · budget denied {report.get('denied',0)}")
    if report.get('extraMods'):
        mods_txt = ', '.join(f"{m['name']} {m['version']}{'(dep)' if m.get('autoDep') else ''}" for m in report['extraMods'])
        lines.append('Extra mods: ' + mods_txt)
    if isinstance(report.get('checkpointWorld'), dict):
        cp = report['checkpointWorld']
        lines.append(f"Checkpoint world: {cp.get('name')} · verified={cp.get('verified')} · wld={cp.get('wldSha256', '')[:12]} · twld={cp.get('twldSha256', '')[:12]}")
    lines.extend(summary)
    for r in results:
        detail = r['reason'].splitlines()[0][:180] if r['reason'] else ''
        lines.append(f"- {r['status']} **{r['id']}** {r['phase']} {detail} · {r['entry']} {r.get('input', r['command'])} · {r['expect']} · {format_rerun_cmd(report, r)}")
        if r.get('after'):
            a = r['after']
            lines.append(f"  - {r.get('ticks') if r.get('ticks') is not None else 'cross-session'} ticks · ({a['tileX']:.1f}, {a['tileY']:.1f}) · {a['Activity']} · HP {a['life']}/{a['max']}")
        if r.get('replies'):
            lines.append('  - '+r['replies'].strip().replace('\n', ' / '))
    evidence.atomic(folder/(stem+'.md'),'\n'.join(lines))
    brief_text = render_brief(report, traces, [e for e in client_rows if e], folder=folder, view=view)
    evidence.atomic(folder/(brief_stem+'.md'), brief_text)
    print(brief_text if brief else '\n'.join(lines), end='' if brief else '\n')
    return exit_code(results)


def replay(folder, name):
    if not name or not re.fullmatch(r'[a-z0-9-]+(?:__r[0-9]+)?', name):
        raise ValueError('Replay requires one exact case ID')
    events = [e for e in evidence.records(folder/'events.jsonl') if e and e['id'] == name]
    def located(data):
        return isinstance(data, dict) and all(type(data.get(k)) in (int, float) for k in ('x', 'y'))
    boss = any(e['kind'] == 'boss-state' and located(e['data']) for e in events)
    slot_to_type = _build_slot_type_map(events)
    npc_names, proj_names, buff_names = _build_entity_names(events)
    bounds = next((e['data'].get('bounds') for e in events if e['kind'] == 'arena' and isinstance(e.get('data'), dict) and isinstance(e['data'].get('bounds'), dict)), None)
    t0 = events[0]['tick'] if events else 0
    frames, hurt, markers = [], [], []
    last_phase = None
    last_wave = None
    for e in events:
        d, kind = e['data'], e['kind']
        dt = e['tick'] - t0
        if kind == 'reply' and isinstance(d, str) and '治疗药水' in d:
            markers.append(dict(t=dt, kind='potion', text='喝药'))
        elif kind == 'field' and isinstance(d, dict) and isinstance(d.get('waveNumber'), int) and d['waveNumber'] != last_wave:
            last_wave = d['waveNumber']
            markers.append(dict(t=dt, kind='wave', text=f"第 {last_wave} 波 (分={d.get('totalInvasionPoints', 0)})"))
        elif kind == 'combat' and isinstance(d, dict) and d.get('kind') in ('death', 'respawn'):
            markers.append(dict(t=dt, kind=d['kind'], text='AI阵亡' if d['kind'] == 'death' else 'AI重生'))
        elif kind in ('owner-down', 'owner-back', 'regrouped', 'recovered'):
            markers.append(dict(t=dt, kind=kind, text=kind))
        if not located(d) or kind not in ('boss-hurt', 'boss-state' if boss else 'position'):
            continue
        unit = 16 if kind == 'position' else 1
        point = dict(t=dt, x=d['x']/unit, y=d['y']/unit)
        if kind == 'boss-hurt':
            source = _proj_label(d.get('projectile'), d.get('projName'), proj_names) or _npc_label(
                d.get('npcType'), d.get('npc'), d.get('npcName'), slot_to_type, npc_names) or '未知来源'
            hurt.append(dict(point, damage=d['damage'], source=source, phase=_normalize_phase(d.get('phase')),
                             wing=d.get('wing'), vx=d.get('vx'), vy=d.get('vy'),
                             cd=d.get('potionCd'), ctrlDead=bool(d.get('ctrlDead')),
                             input=' '.join(k for k in ('L', 'R', 'J', 'D') if d.get(k))))
            continue
        ph = _normalize_phase(d.get('phase'))
        if ph and ph != last_phase:
            if last_phase is not None:
                markers.append(dict(t=dt, kind='phase', text=f'阶段 {last_phase}→{ph}'))
            last_phase = ph
        db = [lbl for b in (d.get('debuffs') or ()) if (lbl := _buff_label(b, buff_names))]
        frames.append(dict(point, tx=d.get('targetX'), ty=d.get('targetY'), hp=d.get('hp', d.get('statLife')),
                           e1=d.get('e1'), e2=d.get('e2'), phase=ph, progress=d.get('progress'),
                           vx=d.get('vx'), vy=d.get('vy'), wing=d.get('wing'), wingMax=d.get('wingMax'),
                           ground=d.get('ground'), hpPct=d.get('hpPct'),
                           cd=d.get('potionCd'), firing=d.get('firing'), ctrlDead=bool(d.get('ctrlDead')),
                           debuffs=db or None,
                           input=' '.join(k for k in ('L', 'R', 'J', 'D') if d.get(k))))
    if not frames:
        raise ValueError('No trajectory samples for ' + name)
    stalls = []
    if not boss and len(frames) >= 3:
        from collections import Counter
        stall_counts = Counter()
        for prev, cur in zip(frames, frames[1:]):
            if ((cur['x'] - prev['x']) ** 2 + (cur['y'] - prev['y']) ** 2) ** 0.5 < 1.0:
                stall_counts[(round(cur['x']), round(cur['y']))] += 1
        stalls = [dict(x=x, y=y, count=cnt) for (x, y), cnt in stall_counts.most_common(6) if cnt >= 2]
    verdict = next((e['data'].get('status') for e in reversed(events)
                    if e['kind']=='result' and isinstance(e['data'], dict)), None)
    label = f"{folder.name} / {name} · 服务端记录 {verdict or '未结束'}"
    payload = json.dumps(dict(label=label, bounds=bounds, frames=frames, hurt=hurt, markers=markers, stalls=stalls), allow_nan=False).replace('<', r'\u003c')
    page = (TOOLS/'replay.html').read_text('utf8').replace('__DATA__', payload)
    path = folder / ('replay-' + name + '.html')
    evidence.atomic(path, page)
    print(path, len(frames), 'samples,', len(hurt), 'hits,', len(markers), 'markers')


def aggregate(names):
    from collections import Counter
    totals = Counter()
    print('Run | Source | World | Difficulty | Case | Status | Reason | Ticks | Primary% | Body DPS | Hurts | Potions | Top Sources | CtrlDeaths | Wave | Score')
    for name in dict.fromkeys(names):
        folder = run_folder(name)
        report = read(folder / 'report.json')
        if report.get('runId') != name:
            raise ValueError('Mismatched report')
        traces = [e for e in evidence.records(folder / 'events.jsonl') if e]
        for row in report['results']:
            metrics = row.get('metrics') or {}
            ev = [e for e in traces if e['id'] == row['id']]
            code = row.get('reasonCode') or reason_code(row, ev)
            if code == 'GOAL_LOST' and reason_code(row, ev) == 'TARGET_OUT_OF_RANGE':
                code = 'TARGET_OUT_OF_RANGE'
            totals[row['status']] += 1
            top_src = ', '.join(f'{k}×{v}' for k, v in hurt_source_counts(ev).most_common(3)) or '-'
            print(name, (report.get('commonHash') or report.get('sourceHash') or '?')[:12],
                  report.get('world', '?'), report.get('difficulty', '?'), row['id'],
                  row['status'], code, metrics.get('elapsedTicks', row.get('ticks')),
                  metrics.get('primaryRatio'), metrics.get('bodyDps'), metrics.get('injuries'),
                  metrics.get('potions'), top_src, metrics.get('ctrlDeaths'),
                  metrics.get('wave'), metrics.get('score'), sep=' | ')
    print('Attempts:', dict(totals))


def serial_key(args, cases):
    files = {p.name: p for p in TOOLS.glob('*.py') if not p.name.startswith('test')}
    for folder, name, ext in [('Worlds', args.world, 'wld'), ('Players', args.player, 'plr')]:
        if not name or Path(name).name != name or ':' in name:
            raise ValueError('Invalid save name')
        for suffix in (ext, 't' + ext):
            files[name+'.'+suffix] = ROOT/'.local/tModLoader'/folder/(name+'.'+suffix)
    return dict(source=compute_source_hash(), toolingAndSaves=compute_source_hash(files),
                tml=tml_fingerprint(args.tml), difficulty=args.difficulty, cases=cases)


def serial(args, cases):
    if args.repeat != 1 or args.extra_mods or args.allow_online or any(
            c.get('requires') or c['suite'] in ('model','protocol','mp2','soak') for c in cases):
        raise ValueError('Serial requires independent offline cases, no extra mods or repeats')
    root = BASE / '.queues'
    root.mkdir(parents=True, exist_ok=True)
    key = serial_key(args, cases)
    if args.resume:
        if not re.fullmatch('[a-f0-9]{16}', args.resume):
            raise ValueError('Invalid queue ID')
        path = root / (args.resume + '.json')
        plan = read(path)
        if plan['key'] != key:
            raise ValueError('Queue inputs changed. Select affected cases for a new queue.')
    else:
        path = root / (uuid.uuid4().hex[:16] + '.json')
        plan = dict(key=key, runs={})
        evidence.atomic(path, json.dumps(plan))
    print('Queue:', path.stem, flush=True)
    codes = []
    for case in cases:
        name = case['id']
        previous = plan['runs'].get(name)
        if previous:
            old = run_folder(previous)
            report = read(old/'report.json')
            if (report['runId'] != previous or report.get('sourceHash') != key['source']
                    or read(old/'cases.json') != [case] or report['difficulty'] != args.difficulty):
                raise ValueError('Inconsistent queue evidence')
            row, = report['results']
            if row['id'] != name:
                raise ValueError('Wrong case in queue')
            if row['status'] in ('PASS', 'FAIL'):
                codes.append(exit_code([row]))
                continue
        if read(path) != plan or (codes and serial_key(args, cases) != key):
            raise ValueError('Queue or inputs changed during execution')
        code = run(args, [case])
        plan['runs'][name] = args.last_run
        evidence.atomic(path, json.dumps(plan))
        codes.append(code)
        result = read(run_folder(args.last_run)/'report.json')
        if result.get('runState') != 'completed' or (code and args.fail_fast):
            break
    aggregate(plan['runs'].values())
    return max(codes, default=0)


def parse_pipeline_spec(spec, catalog):
    """Parse inline 'case1:cp1,case2:cp2' or JSON file [{'case': ..., 'checkpoint': ...}]."""
    by_id = {c['id']: c for c in catalog}
    raw_items = []
    spec_str = str(spec or '').strip()
    if not spec_str:
        raise ValueError('Empty pipeline specification')
    spec_path = Path(spec_str)
    if spec_str.endswith('.json') and spec_path.is_file():
        loaded = read(spec_path)
        if not isinstance(loaded, list) or not loaded:
            raise ValueError('Pipeline JSON must be a non-empty list of {case, checkpoint}')
        for entry in loaded:
            if not isinstance(entry, dict) or not entry.get('case') or not entry.get('checkpoint'):
                raise ValueError('Invalid pipeline step in JSON: ' + str(entry))
            raw_items.append((str(entry['case']).strip(), str(entry['checkpoint']).strip()))
    else:
        for chunk in spec_str.split(','):
            chunk = chunk.strip()
            if not chunk:
                continue
            if ':' not in chunk:
                raise ValueError(f"Invalid pipeline step '{chunk}' (expected case:checkpoint)")
            cid, cp = chunk.split(':', 1)
            raw_items.append((cid.strip(), cp.strip()))
    if not raw_items:
        raise ValueError('Pipeline contains no steps')
    steps = []
    seen_cps = set()
    for cid, cp in raw_items:
        if cid not in by_id:
            raise ValueError(f'Unknown case in pipeline: {cid}')
        row = by_id[cid]
        if cid == 'disk-reload' or row['suite'] in ('model', 'protocol', 'mp2', 'soak') or row.get('requires'):
            raise ValueError(f'Pipeline only supports independent offline cases: {cid}')
        if not cp or not re.fullmatch(r'[A-Za-z0-9_.-]+', cp) or cp in ('.', '..') or '..' in cp:
            raise ValueError('Invalid checkpoint name in pipeline: ' + str(cp))
        if cp in seen_cps:
            raise ValueError('Duplicate checkpoint target in pipeline: ' + cp)
        seen_cps.add(cp)
        steps.append(dict(case=cid, checkpoint=cp))
    return steps


def run_pipeline(args, steps, catalog=None, worlds_dir=None):
    """Execute a resumable progression pipeline where each verified checkpoint feeds the next step."""
    if args.repeat != 1 or args.extra_mods or args.allow_online:
        raise ValueError('Pipeline requires offline single-repeat execution without extra mods')
    catalog = catalog_rows() if catalog is None else catalog
    by_id = {c['id']: c for c in catalog}
    target_worlds = Path(worlds_dir) if worlds_dir is not None else (ROOT / '.local/tModLoader/Worlds')
    root = BASE / '.queues'
    root.mkdir(parents=True, exist_ok=True)
    key = dict(mode='pipeline', initialWorld=args.world, player=args.player,
               difficulty=args.difficulty, tml=tml_fingerprint(args.tml), steps=steps)
    if args.resume:
        if not re.fullmatch('[a-f0-9]{16}', args.resume):
            raise ValueError('Invalid queue ID')
        path = root / (args.resume + '.json')
        plan = read(path)
        if plan.get('key') != key:
            raise ValueError('Pipeline inputs changed (world/player/difficulty/steps). Start a new pipeline.')
    else:
        path = root / (uuid.uuid4().hex[:16] + '.json')
        plan = dict(key=key, completed={}, runs=[])
        evidence.atomic(path, json.dumps(plan, ensure_ascii=False, indent=2))

    # Upfront collision check for all uncompleted steps so we fail before step 1 instead of step N.
    for step in steps:
        cp = step['checkpoint']
        done = plan['completed'].get(cp)
        if done and done.get('verified'):
            wld = target_worlds / (cp + '.wld')
            if not wld.is_file() or hashlib.sha256(wld.read_bytes()).hexdigest() != done.get('wldSha256'):
                raise ValueError(f"Completed pipeline checkpoint '{cp}' missing or altered on disk")
        else:
            validate_checkpoint_name(cp, worlds_dir=target_worlds)

    print(f'Pipeline Queue: {path.stem} ({len(steps)} steps from {args.world})', flush=True)
    current_world = args.world
    last_code = 0
    for idx, step in enumerate(steps, 1):
        cid, cp = step['case'], step['checkpoint']
        done = plan['completed'].get(cp)
        if done and done.get('verified'):
            print(f'[{idx}/{len(steps)}] Skip verified {cid} -> {cp} (run {done.get("runId")})', flush=True)
            current_world = cp
            continue
        print(f'[{idx}/{len(steps)}] Run {cid} on {current_world} -> {cp}', flush=True)
        step_args = argparse.Namespace(**vars(args))
        step_args.world = current_world
        step_args.checkpoint_world = cp
        code = run(step_args, [by_id[cid]])
        run_id = step_args.last_run
        plan['runs'].append(run_id)
        rep = read(run_folder(run_id) / 'report.json')
        cp_info = rep.get('checkpointWorld') or {}
        if code == 0 and cp_info.get('verified') is True:
            plan['completed'][cp] = dict(case=cid, runId=run_id, verified=True,
                                         wldSha256=cp_info.get('wldSha256'), twldSha256=cp_info.get('twldSha256'))
            evidence.atomic(path, json.dumps(plan, ensure_ascii=False, indent=2))
            current_world = cp
        else:
            evidence.atomic(path, json.dumps(plan, ensure_ascii=False, indent=2))
            last_code = code or 2
            print(f'Pipeline stopped at step {idx}/{len(steps)} ({cid}). Resume with: -Resume {path.stem}', flush=True)
            break
    if plan['runs']:
        aggregate(plan['runs'])
    return last_code


if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    for opt in ('suite', 'case', 'world', 'player', 'extra-mods'):
        parser.add_argument('--'+opt)
    parser.add_argument('--tml', type=Path, required=True)
    parser.add_argument('--timeout', type=int, required=True)
    parser.add_argument('--allow-online', action='store_true')
    parser.add_argument('--retry', action='store_true')
    parser.add_argument('--report', action='store_true')
    for option in ('reverse','new-only','list','stop','no-cache','brief','diagnose','validate','compile-check','fast','changed','prune','fail-fast'):
        parser.add_argument('--'+option,action='store_true')
    parser.add_argument('--keep',type=int,default=10)
    parser.add_argument('--repeat',type=int,default=1)
    parser.add_argument('--boot-retries',type=int,default=1)
    parser.add_argument('--wait-lock',type=int,default=0)
    parser.add_argument('--rerun-failed')
    parser.add_argument('--view',default='auto',choices=('auto','boss','route','all'))
    parser.add_argument('--difficulty',default='master',choices=('classic','expert','master'))
    parser.add_argument('--baseline')
    parser.add_argument('--clean')
    parser.add_argument('--from-run')
    parser.add_argument('--recover')
    parser.add_argument('--max-requests',type=int,default=4)
    parser.add_argument('--max-cases',type=int,default=1)
    parser.add_argument('--compress', action='store_true')
    parser.add_argument('--no-compress', action='store_true')
    parser.add_argument('--serial', action='store_true')
    parser.add_argument('--resume')
    parser.add_argument('--aggregate')
    parser.add_argument('--replay', action='store_true')
    parser.add_argument('--window')
    parser.add_argument('--around-injury', type=int)
    parser.add_argument('--tail', type=float)
    parser.add_argument('--history', action='store_true')
    parser.add_argument('--last', type=int, default=10)
    parser.add_argument('--compare')
    parser.add_argument('--checkpoint-world')
    parser.add_argument('--pipeline')
    parser.add_argument('--list-worlds', action='store_true')
    parser.add_argument('--skip-fixture-check', action='store_true')
    args = parser.parse_args()
    if args.list_worlds:
        print(render_worlds(), end='')
        raise SystemExit(0)
    if args.pipeline:
        steps = parse_pipeline_spec(args.pipeline, catalog_rows())
        raise SystemExit(run_pipeline(args, steps))
    if args.history:
        print(render_history(BASE, case_id=args.case, limit=max(1, args.last)), end='')
        raise SystemExit(0)
    if args.compare:
        pair = [p.strip() for p in args.compare.split(',') if p.strip()]
        if len(pair) != 2:
            parser.error('Compare requires two run IDs: -Compare runA,runB')
        print(render_compare(run_folder(pair[0]), run_folder(pair[1]), case_id=args.case), end='')
        raise SystemExit(0)
    if args.replay:
        if not args.from_run or not args.case:
            parser.error('Replay requires -FromRun and -Case')
        replay(run_folder(args.from_run), args.case)
        raise SystemExit(0)
    if args.aggregate:
        aggregate(args.aggregate.split(','))
        raise SystemExit(0)
    if (args.serial or args.resume) and not (args.case or args.changed or args.suite != 'all'):
        parser.error('Specify -Case, -Suite or -Changed for serial execution or resume')
    if args.prune:
        prune_runs(args.keep)
        raise SystemExit(0)
    if args.clean:
        clean(args.clean)
        raise SystemExit(0)
    if args.validate or args.compile_check:
        errors, warnings, summary = validate_environment(args)
        if summary:
            print(f"LiveTest preflight: {summary['totalCases']} cases / {summary['suites']} suites ({summary['slowCases']} slow) · {summary['world']}/{summary['player']}")
            if summary.get('extraMods'):
                print('Extra mods:', ', '.join(f"{m['name']} {m['version']}{'(dep)' if m['autoDep'] else ''}" for m in summary['extraMods']))
            if summary.get('compileCheck'):
                cc = summary['compileCheck']
                print(f"Compile check: {'PASS' if cc['ok'] else 'FAIL'} ({cc['seconds']}s)")
            if summary.get('fixtureCheck'):
                fc = summary['fixtureCheck']
                tail = fc['output'][-1] if fc.get('output') else ''
                print(f"Fixture self-check: {'PASS' if fc['ok'] else 'FAIL'} ({fc['seconds']}s)" + (f" · {tail}" if tail else ''))
        for w in warnings:
            print('WARN:', w)
        for e in errors:
            print('ERROR:', e)
        raise SystemExit(2 if errors else 0)
    if args.diagnose:
        raise SystemExit(diagnose(args))
    if args.recover:
        folder=run_folder(args.recover)
        lease=Job(BASE)
        try:
            manifest=read(folder/'manifest.json')
            if manifest.get('runId')!=folder.name: parser.error('Wrong run')
            raise SystemExit(publish(folder,manifest,read(folder/'cases.json'),None,True,brief=args.brief,view=args.view))
        finally:
            lease.close()
    if args.stop:
        active=list(BASE.glob('*/active'))
        if not active: parser.error('No active run')
        (max(active,key=lambda p:p.stat().st_mtime).parent/'stop').touch()
        raise SystemExit(0)
    if args.list:
        if args.changed or args.case or args.fast or (args.suite and args.suite != 'all'):
            rows = select(args)
        else:
            rows = catalog_rows()
        for c in rows:
            tag = ' [slow]' if is_slow(c) else ''
            print(c['suite'], c['id'] + tag, c['expect'])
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
    tests = expand_repeats(tests, args.repeat)
    tests.sort(key=lambda t:(t.get('baseId') or t['id'])=='disk-reload')
    if tests:
        if args.serial or args.resume:
            if args.case and not args.reverse:
                order = list(dict.fromkeys(args.case.split(',')))
                tests.sort(key=lambda c: order.index(c['id']) if c['id'] in order else -1)
            raise SystemExit(serial(args, tests))
        raise SystemExit(run(args, tests))
