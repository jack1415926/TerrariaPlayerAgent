"""Read-only interpretation of LiveTest evidence. Verdicts belong to the runner."""
import json
import trace_io
import math
import re
from collections import Counter, defaultdict
from datetime import datetime, timedelta


STATUS = ('PASS', 'FAIL', 'BLOCKED', 'SKIP', 'TIMEOUT', 'ERROR', 'INCONCLUSIVE')
MANUAL = ['输入法、面板布局、阅读体验和外观渲染', '真人视角下的动作自然度和画面流畅度',
          '双真人权限、晚加入及断线同步（暂缓）', '授权后的真实模型交互体验']


def _time(event):
    try:
        # DateTime.UtcNow uses seven fractional digits. Python 3.10 accepts six.
        value = re.sub(r'(\.\d{6})\d+', r'\1', event['time']).replace('Z', '+00:00')
        return datetime.fromisoformat(value).astimezone()
    except (KeyError, TypeError, ValueError):
        return None


def _milliseconds(start, end):
    a, b = _time(start or {}), _time(end or {})
    if a and b and b >= a:
        return round((b - a).total_seconds() * 1000, 2)
    return None


def _client_events(folder):
    indexed = defaultdict(list)
    invalid = 0
    path = folder / 'client-events.jsonl'
    for line in trace_io.lines(path):
        try:
            event = json.loads(line)
            if not isinstance(event['data'], dict) or not _time(event):
                raise ValueError('Invalid client event')
            indexed[event['id']].append(event)
        except (KeyError, ValueError, TypeError):
            invalid += 1
    return indexed, invalid


def _correlate(diagnostics, by_case):
    """Log times are local time-of-day. Don't assign startup or inter-case errors."""
    windows = []
    for name, events in by_case.items():
        if events:
            start, end = _time(events[0]), _time(events[-1])
            if start and end:
                windows.append((name, start, end))
    groups = {}
    for side, items in diagnostics.items():
        for item in items:
            key = side, item.get('exception'), item.get('frame')
            group = groups.setdefault(key, dict(side=side, exception=key[1], frame=key[2],
                                                count=0, cases=Counter(), unassigned=0))
            group['count'] += 1
            ids = set()
            try:
                clock = datetime.strptime(item.get('time', ''), '%H:%M:%S.%f').time()
            except (ValueError, TypeError):
                clock = None
            if clock:
                for name, start, end in windows:
                    for date in {start.date(), end.date()}:
                        instant = datetime.combine(date, clock, start.tzinfo)
                        if start < instant + timedelta(milliseconds=1) and instant <= end:
                            ids.add(name)
            if len(ids) == 1:
                group['cases'][ids.pop()] += 1
            else:
                group['unassigned'] += 1
    return list(groups.values())


def _interval(start, end):
    if isinstance(start, int) and isinstance(end, int) and end >= start:
        return end - start
    return None


def goal_continuity(case, events):
    goal = case.get('boundGoal')
    changes = [e['data'].get('goal') for e in events if e['kind'] == 'goal-change']
    if not goal:
        return 'unbound'
    observed = changes or [e['data'].get('goal') for e in events if e['kind'] == 'stage']
    if not changes:
        observed = observed[next((i for i, g in enumerate(observed) if g is not None), len(observed)):]
    if any(value != goal for value in observed) or (case.get('after') or {}).get('CurrentGoalId') != goal:
        return 'interrupted'
    return 'continuous' if changes else 'sampled' if observed else 'unverified'


def assistance_metrics(case, events, client):
    # Only the execution window is supplied here. "automatic" on a packet
    # identifies the chat transport, not who initiated a second instruction.
    def death_fixture(d):
        return case.get('id') in ('event-recovery', 'combat-heal-ctrl-dead') and d.get('purpose') == 'fixture-death' and (
            (d.get('entry'), d.get('command')) in {('runner', 'knockout'), ('action', 'test_death')})
    commands = [e['data'] for e in events if e['kind'] == 'send' and not death_fixture(e['data'])]
    first = commands[0] if commands else {}
    reissues = sum(c.get('purpose') == 'support-reissue' or
                   (c.get('entry'), c.get('command')) == (first.get('entry'), first.get('command'))
                   for c in commands[1:])
    interventions = sum(e['kind'] == 'fixture-action' or e['kind'] == 'send' and death_fixture(e['data']) for e in events)
    packets = [e for e in events if e['kind'] == 'received']
    decisions = [e['data'] for e in events if e['kind'] == 'accepted']
    support = None
    automatic = assisted = 0
    resent = False
    for e in events:
        if e['kind'] == 'send' and e['data'].get('purpose') == 'support-reissue':
            resent = True
        if e['kind'] == 'support-change':
            active = e['data']['following']
            if active and support is False:
                assisted += int(resent)
                automatic += int(not resent)
            support = active
            resent = False
    # Continuous support never toggles off while dead. Count the observed post-respawn
    # hit separately from a false -> true follow transition.
    if case.get('id') == 'event-recovery' and not reissues and any(e['kind'] == 'recovered' for e in events):
        automatic += 1
    extra = max(0, len(commands) - 1)
    unpaired = max(0, len(packets) - len(commands))
    sent = {e['data'].get('sequence'): e['data'] for e in client if e['kind'] == 'sent'}
    matched = [sent.get(e['data'].get('sequence'), {}) for e in packets]
    external = None
    if commands and all(c.get('entry') == 'goal' for c in commands) and matched and all(
            'dispatchSerial' in packet for packet in matched):
        serials = {c.get('serial') for c in commands} - {None}
        external = sum(packet['dispatchSerial'] not in serials for packet in matched)
    mode = 'assisted' if extra or interventions or external else 'unknown' if not commands or unpaired else 'fixture-only'
    continuity = goal_continuity(case, events)
    if not (case.get('contract') or {}).get('requireOriginalGoal') and case.get('setup') != 'boss':
        continuity = 'not-required'
    autonomous = (mode == 'fixture-only' and continuity == 'continuous' and case.get('status') == 'PASS'
                  and len(packets) == 1 and decisions == [True] and external == 0)
    return dict(mode=mode, autonomousExecution=autonomous, initialInstructions=int(bool(commands)), reissues=reissues,
                otherFollowups=extra-reissues, fixtureActions=interventions,
                accepted=sum(x is True for x in decisions), rejected=sum(x is False for x in decisions),
                unpairedPackets=unpaired, outsideDispatch=external, manualInterventions=0 if external == 0 else None,
                autoRecoveries=automatic if support is not None else None,
                assistedRecoveries=assisted if support is not None else None,
                originalGoal=continuity)


def interaction_metrics(case, events, client):
    # Exclude startup, stop acknowledgements and fixture operations.
    initial = next((i for i, e in enumerate(events) if e['kind'] == 'before'), len(events))
    events = events[initial:]
    received = [e for e in events if e['kind'] == 'received']
    sent = [e for e in client if e['kind'] == 'sent']
    first = received[0] if received else {}
    sequence = first.get('data', {}).get('sequence')
    packet = next((e for e in sent if sequence is not None and e['data'].get('sequence') == sequence), None)
    enqueue = next((e for e in events if e['kind'] == 'send'), {})
    stages = [e for e in events if e['kind'] == 'stage']
    first_goal = next((e for e in stages if e['data'].get('goal')), {})
    controls = next((e for e in stages if e['data'].get('controls')), {})
    host = next((e for e in stages if e['data'].get('intent') == 'host'), {})
    outcome = next((e for e in events if e['kind'] == 'host-result'), {})
    replies = [e for e in events if e['kind'] == 'reply']
    turn = next((e for e in events if e['kind'] in ('accepted', 'reply')), {})
    prompts = [re.sub(r'^\[TPA[^\]]*\]\s*', '', e['data']) for e in replies
               if isinstance(e['data'], str) and ('直接回复' in e['data'] or '请补充' in e['data'])]
    intents = [e['data'].get('intent') for e in stages]
    asks = sum(v == 'clarification' and (i == 0 or intents[i - 1] != v) for i, v in enumerate(intents))
    receipt = case.get('receipt') or {}
    accepted = receipt.get('acceptedTick')
    observed = {e['data'].get('goal') for e in stages} - {None}
    if _interval(first.get('tick'), accepted) is None or observed and receipt.get('id') not in observed:
        receipt = {}
        accepted = first_goal.get('tick')
    started = receipt.get('startedTick')
    elapsed = receipt.get('elapsedTicks')
    finished = accepted + elapsed if isinstance(elapsed, int) and isinstance(accepted, int) else None
    serials = {e['data'].get('serial') for e in events if e['kind'] == 'send'} - {None}
    dispatches = [e['data'].get('entry') for e in client if e['kind'] == 'dispatch' and e['data'].get('serial') in serials]
    return dict(
        assistance=assistance_metrics(case, events, client),
        messages=len(received), confirmations=sum(e['data'].get('text') == '确认' for e in received),
        clarifications=max(asks, len(prompts)), repeatedQuestions=len(prompts) - len(set(prompts)),
        proposals=sum('提议：' in str(e['data']) for e in replies),
        clientSent=len(sent), dispatches=dispatches,
        clientToServerMs=_milliseconds(packet, first), serverDecisionMs=_milliseconds(first, turn),
        hostPendingMs=_milliseconds(host, outcome), firstResponseMs=_milliseconds(packet, replies[0] if replies else None),
        queuedToAcceptanceTicks=_interval(enqueue.get('tick'), accepted),
        acceptanceToStartTicks=_interval(accepted, started),
        startToEndTicks=_interval(started, finished),
        firstControlsTicks=_interval(first.get('tick'), controls.get('tick')),
        observedMs=_milliseconds(enqueue, events[-1] if events else None))


def _mirror(events, client):
    samples = {e['tick']: e['data'] for e in events if e['kind'] in ('before', 'sample', 'position') and 'tick' in e}
    start = _time(next((e for e in events if e['kind'] == 'before'), {}))
    end = _time(events[-1]) if events else None
    mirrors = [e['data'] for e in client if e['kind'] == 'mirror' and start and end and start <= _time(e) <= end]
    offsets = []
    for frame in mirrors:
        server = samples.get(frame.get('serverTick'))
        if server and all(isinstance(t.get(k), (float, int)) for t in (server, frame) for k in ('x', 'y')):
            offsets.append(math.hypot(server['x'] - frame['x'], server['y'] - frame['y']))
    return dict(samples=len(mirrors), exists=sum(bool(f.get('exists')) for f in mirrors), sameTickPairs=len(offsets),
                maxOffsetPx=round(max(offsets), 2) if offsets else None)


def reason_code(case, events=()):
    status, phase = case['status'], case.get('phase')
    reason = (case.get('reason') or '').lower()
    if status in ('PASS', 'SKIP'):
        return status
    if reason.startswith('game exited early'):
        return 'SERVER_CRASH' if "'server'" in reason else 'CLIENT_CRASH'
    if status == 'BLOCKED':
        return 'FIXTURE_INVALID' if phase in ('settle', 'prepare') or 'fixture invalid' in reason else 'PREREQUISITE'
    if status == 'TIMEOUT':
        return 'FRAMEWORK_TIMEOUT' if reason.startswith(('boot stall', 'no client mirror', 'no startup', 'watchdog')) else 'OBSERVATION_TIMEOUT'
    if status == 'INCONCLUSIVE':
        return 'EVIDENCE_MISSING'
    if status == 'ERROR':
        return 'EVIDENCE_MISSING' if phase == 'evidence' else 'FRAMEWORK_ERROR'
    terminal = next((e['data'].get('terminal') for e in reversed(events)
                     if e['kind'] == 'boss-metrics' and isinstance(e['data'], dict)), None)
    if 'aidead=true' in reason or terminal == 'ai-death' or reason.startswith('ai-death') or (case.get('after') or {}).get('dead'):
        return 'AI_DEATH'
    if terminal == 'boss-despawn' or reason.startswith('boss-despawn'):
        return 'BOSS_DESPAWN'
    if 'controllerdead=true' in reason or 'controller died' in reason or 'controller death' in reason:
        return 'CONTROLLER_DEATH'
    replies = case.get('replies') or ''
    if '目标离开本次战斗范围' in replies and (phase == 'continuity' or 'original attack order ended' in reason or terminal == 'goal-stopped'):
        return 'TARGET_OUT_OF_RANGE'
    if 'out of range' in reason or '超出攻击范围' in reason:
        return 'TARGET_OUT_OF_RANGE'
    if 'route blocked' in reason or '路线受阻' in reason:
        return 'ROUTE_BLOCKED'
    if phase == 'continuity' or terminal == 'goal-stopped' or 'original attack order ended' in reason or 'stopped=true' in reason:
        return 'GOAL_LOST'
    if 'attributed=false' in reason or 'damage direct=' in reason or 'unattributed' in reason:
        return 'ATTRIBUTION_MISMATCH'
    return 'ASSERTION_FAILED'


def _group(case):
    status, phase = case['status'], case.get('phase')
    if status != 'FAIL':
        return dict(ERROR='测试工具或启动错误', BLOCKED='前置条件受阻', TIMEOUT='限时内未完成',
                    INCONCLUSIVE='证据不足', SKIP='未执行').get(status)
    if phase == 'interaction':
        return '交互次数不符合预期'
    if phase == 'phrasing':
        return '离线同义表达未覆盖（不代表执行器缺陷）'
    if phase == 'client-sync':
        return '客户端镜像观察'
    if phase == 'offline-routing':
        return '离线消息分发'
    if phase == 'item-resolution':
        return '物品名称识别'
    return f"{case['suite']} / {phase or '未知阶段'}"


def _metrics(case):
    physics = (case.get('after') or {}).get('physics') or {}
    motion = physics.get('motion') or (case.get('after') or {}).get('motion') or {}
    return {'ticks': case.get('ticks'), **{k: physics.get(k) for k in ('distance', 'peak', 'stalls', 'turns')},
            **{k: motion.get(k) for k in ('meanPxPerTick', 'firstNear', 'searchCalls', 'maxBeyond')}}


def _domain_metrics(case, events):
    boss = next((e['data'] for e in reversed(events) if e.get('kind') == 'boss-metrics' and isinstance(e.get('data'), dict)), None)
    if boss:
        m = dict(kind='boss', hits=boss.get('bossHits'), bodyDmg=boss.get('bodyDamage'),
                 handDmg=boss.get('handDamage'), injuries=boss.get('injuries'),
                 lostLife=boss.get('lostLife'), closeTicks=boss.get('closeTicks'),
                 meanRange=round(boss['meanRange'], 1) if isinstance(boss.get('meanRange'), (int, float)) else None,
                 turns=boss.get('turns'), potions=boss.get('potions'))
        if 'killedPrimary' in boss:
            m.update(terminal=boss.get('terminal'), inferredDot=boss.get('dotDamage', 0) + boss.get('secondDotDamage', 0),
                     starDamage=boss.get('starDamage', 0) + boss.get('secondStarDamage', 0),
                     externalOrUnknown=boss.get('envDamage', 0) + boss.get('secondEnvDamage', 0))
        if boss.get('secondDamage'):
            m['secondDmg'] = boss.get('secondDamage')
        if boss.get('envDamage'):
            m['envDmg'] = boss.get('envDamage')
        if boss.get('secondEnvDamage'):
            m['secondEnvDmg'] = boss.get('secondEnvDamage')
        if boss.get('initialLife'):
            m['initialLife'] = boss.get('initialLife')
            init_total = boss['initialLife'] + (boss.get('secondInitialLife') or 0) - (boss.get('starDamage') or 0) - (boss.get('secondStarDamage') or 0)
            primary_total = sum(boss.get(k, 0) for k in ('bodyDamage', 'dotDamage', 'secondDamage', 'secondDotDamage'))
            if init_total > 0:
                m['primaryRatio'] = round(100.0 * primary_total / init_total, 1)
        if boss.get('projInjuries') is not None:
            m['projInjuries'] = boss.get('projInjuries')
        if boss.get('zeroInputPct') is not None:
            m['zeroInputPct'] = boss.get('zeroInputPct')
        if boss.get('elapsedTicks') is not None:
            m['elapsedTicks'] = boss.get('elapsedTicks')
            if boss['elapsedTicks'] and 'bodyDamage' in boss:
                primary = sum(boss.get(k, 0) for k in ('bodyDamage', 'dotDamage', 'secondDamage', 'secondDotDamage'))
                m['bodyDps'] = round(primary * 60 / boss['elapsedTicks'], 1)
        if boss.get('bossShots'):
            m['shots'] = boss.get('bossShots')
        if boss.get('firingPct') is not None:
            m['firingPct'] = boss.get('firingPct')
        if boss.get('missedHealTicks'):
            m['missedHealTicks'] = boss.get('missedHealTicks')
        if boss.get('controllerDeaths'):
            m['ctrlDeaths'] = boss.get('controllerDeaths')
        return m
    field = next((e['data'] for e in reversed(events) if e.get('kind') == 'field' and isinstance(e.get('data'), dict)), None)
    if field:
        return dict(kind='field', wave=field.get('peakWave', field.get('waveNumber')),
                    score=field.get('peakPoints', field.get('totalInvasionPoints')),
                    hits=field.get('fieldHits'), bossHits=field.get('fieldBossHits'), bossKills=field.get('bossKills'),
                    damage=field.get('fieldDamage'), hurt=field.get('fieldHurt'),
                    aiDeaths=field.get('fieldDeaths'), ctrlDeaths=field.get('controllerDeaths'),
                    potions=field.get('potions'))
    guard = next((e['data'] for e in reversed(events) if e.get('kind') == 'guard-metrics' and isinstance(e.get('data'), dict)), None)
    if guard:
        return dict(kind='guard', hits=guard.get('hitCount'), lastHit=guard.get('lastHit'),
                    damage=guard.get('damage'), life=guard.get('statLife'), potions=guard.get('potions'))
    survey_ev = next((e['data'] for e in reversed(events) if e.get('kind') == 'survey' and isinstance(e.get('data'), dict)), None)
    if survey_ev:
        sv = survey_ev.get('evidence') or (survey_ev.get('receipt') or {}).get('evidence')
        if isinstance(sv, dict):
            return dict(kind='survey', ticks=case.get('ticks'), farthest=sv.get('farthest') or sv.get('farthestTiles'),
                        scans=sv.get('scans') or sv.get('observations'), legs=sv.get('legs'),
                        spent=sv.get('spent') or sv.get('miningAllocated'), received=sv.get('received') or sv.get('minedReceived'))
    if case.get('suite') in ('follow', 'movement', 'mobility'):
        m = _metrics(case)
        if any(m.get(k) is not None for k in ('firstNear', 'stalls', 'meanPxPerTick')):
            return dict(kind='motion', ticks=m.get('ticks'), firstNear=m.get('firstNear'),
                        stalls=m.get('stalls'), turns=m.get('turns'),
                        meanPx=round(m['meanPxPerTick'], 2) if isinstance(m.get('meanPxPerTick'), (int, float)) else None,
                        searches=m.get('searchCalls'))
    return None


def _median(vals):
    s = sorted(vals)
    n = len(s)
    mid = n // 2
    return s[mid] if n % 2 == 1 else round((s[mid - 1] + s[mid]) / 2, 2)


_REPEAT_KEYS = ('ticks', 'bodyDmg', 'secondDmg', 'handDmg', 'envDmg', 'primaryRatio', 'bodyDps',
                'firingPct', 'injuries', 'projInjuries', 'lostLife', 'potions', 'hits', 'turns', 'zeroInputPct',
                'meanRange', 'farthest', 'stalls', 'firstNear', 'meanPx', 'score', 'damage')


def _repeat_summary(results):
    if not any((r.get('repeatTotal') or 0) > 1 for r in results):
        return []
    grouped = defaultdict(list)
    for r in results:
        if (r.get('repeatTotal') or 0) > 1:
            grouped[r.get('baseId') or r['id']].append(r)
    rows = []
    for base_id, items in grouped.items():
        total = len(items)
        passed = sum(r.get('status') == 'PASS' for r in items)
        statuses = dict(Counter(r.get('status') for r in items))
        stats = {}
        for key in _REPEAT_KEYS:
            vals = []
            for r in items:
                v = r.get('ticks') if key == 'ticks' else (r.get('metrics') or {}).get(key)
                if isinstance(v, (int, float)) and not isinstance(v, bool):
                    vals.append(v)
            if vals:
                stats[key] = dict(min=min(vals), median=_median(vals), max=max(vals))
        rows.append(dict(baseId=base_id, total=total, passed=passed,
                         passRate=round(100.0 * passed / total, 1) if total else 0.0,
                         statuses=statuses, stats=stats))
    return rows


def _repeat_table(repeat_rows):
    if not repeat_rows:
        return []
    lines = ['', '## 多轮稳定性统计 (Repeat)', '', '|用例|通过率|状态分布|关键指标 (min / med / max)|', '|---|---|---|---|']
    for row in repeat_rows:
        st_txt = ', '.join(f'{k}={v}' for k, v in sorted(row['statuses'].items()))
        m_parts = []
        for k, s in row['stats'].items():
            if s['min'] == s['max']:
                m_parts.append(f"{k}={s['median']}")
            else:
                m_parts.append(f"{k}={s['min']}/{s['median']}/{s['max']}")
        lines.append(f"|{row['baseId']}|{row['passed']}/{row['total']} ({row['passRate']}%)|{st_txt}|{', '.join(m_parts) or '-'}|")
    return lines


_BOSS_PROJ_NAMES = {
    55: 'Stinger', 83: 'EyeLaser', 84: 'PinkLaser', 96: 'CursedFlame', 100: 'DeathLaser',
    101: 'EyeFire', 102: 'PrimeBomb', 258: 'Fireball', 259: 'EyeBeam', 270: 'Skull', 275: 'Seed',
    276: 'PoisonSeed', 277: 'ThornBall', 326: 'GreekFire', 327: 'GreekFire', 328: 'GreekFire',
    329: 'FlamingWood', 384: 'SharknadoBolt', 385: 'Sharknado', 386: 'Cthulunado',
    452: 'PhantasmalEye', 454: 'PhantasmalSphere', 455: 'PhantasmalDeathray', 462: 'PhantasmalBolt',
    464: 'CultistIceMist', 465: 'CultistLightningOrb', 466: 'CultistLightningArc', 467: 'CultistFireball',
    577: 'VortexLaser', 578: 'VortexVortexLightning', 580: 'VortexLightning', 581: 'VortexAcid',
    605: 'SlimeSpike', 871: 'RainbowStreak', 872: 'LastingRainbow', 919: 'FairyQueenLance',
    923: 'FairyQueenSunDance', 924: 'FairyQueenMagicItemShot',
}

_BUFF_NAMES = {
    20: 'Poisoned', 24: 'OnFire', 30: 'Bleeding', 31: 'Confused', 32: 'Slow', 33: 'Weak',
    39: 'CursedInferno', 44: 'Frostburn', 46: 'Chilled', 47: 'Frozen', 69: 'Ichor', 70: 'Venom',
    144: 'Electrified', 145: 'MoonLeech', 164: 'VortexDebuff',
}

_NPC_NAMES = {
    4: 'EyeofCthulhu', 13: 'EaterofWorldsHead', 14: 'EaterofWorldsBody', 15: 'EaterofWorldsTail',
    35: 'SkeletronHead', 36: 'SkeletronHand', 50: 'KingSlime', 113: 'WallofFlesh', 114: 'WallofFleshEye',
    125: 'Retinazer', 126: 'Spazmatism', 127: 'SkeletronPrime', 128: 'PrimeCannon', 129: 'PrimeSaw',
    130: 'PrimeVice', 131: 'PrimeLaser', 134: 'TheDestroyer', 135: 'TheDestroyerBody', 136: 'TheDestroyerTail',
    139: 'Probe', 222: 'QueenBee', 245: 'Golem', 246: 'GolemHead', 247: 'GolemFistLeft', 248: 'GolemFistRight',
    249: 'GolemHeadFree', 262: 'Plantera', 264: 'PlanterasTentacle', 266: 'BrainofCthulhu', 267: 'Creeper',
    325: 'MourningWood', 327: 'Pumpking', 344: 'Everscream', 345: 'IceQueen', 346: 'SantaNK1',
    370: 'DukeFishron', 371: 'DetonatingBubble', 372: 'Sharkron', 373: 'Sharkron2',
    396: 'MoonLordHead', 397: 'MoonLordHand', 398: 'MoonLordCore', 400: 'MoonLordFreeEye', 401: 'MoonLordLeechBlob',
    422: 'LunarTowerVortex', 425: 'VortexRifleman', 426: 'VortexHornetQueen', 427: 'VortexHornet', 428: 'VortexLarva',
    439: 'CultistBoss', 440: 'CultistBossClone', 493: 'LunarTowerStardust', 507: 'LunarTowerNebula',
    517: 'LunarTowerSolar', 521: 'AncientLight', 522: 'AncientDoom', 523: 'AncientCultistSquidhead',
    636: 'HallowBoss',
}


def _build_entity_names(events):
    """Build dynamic NPC/projectile/buff name tables from C# id-names events and inline labels."""
    npcs, projs, buffs = {}, {}, {}
    for ev in events or ():
        kind = ev.get('kind')
        d = ev.get('data')
        if not isinstance(d, dict):
            continue
        if kind == 'id-names':
            for src, dst in (('npc', npcs), ('proj', projs), ('buff', buffs)):
                raw = d.get(src)
                if isinstance(raw, dict):
                    for k, v in raw.items():
                        try:
                            ik = int(k)
                        except (TypeError, ValueError):
                            continue
                        if isinstance(v, str) and v:
                            dst[ik] = v
        elif kind in ('boss-hurt', 'combat'):
            nt, nn = d.get('npcType'), d.get('npcName')
            if isinstance(nt, int) and nt > 0 and isinstance(nn, str) and nn:
                npcs[nt] = nn
            pt, pn = d.get('projectile'), d.get('projName')
            if isinstance(pt, int) and pt > 0 and isinstance(pn, str) and pn:
                projs[pt] = pn
    return npcs, projs, buffs


def _proj_label(proj_id, name=None, proj_names=None):
    if not isinstance(proj_id, int) or proj_id <= 0:
        return None
    label = name or (proj_names or {}).get(proj_id) or _BOSS_PROJ_NAMES.get(proj_id)
    return f'{label}({proj_id})' if label else f'proj#{proj_id}'


def _npc_label(npc_type=None, npc_slot=None, name=None, slot_to_type=None, npc_names=None):
    resolved_type = npc_type if isinstance(npc_type, int) and npc_type > 0 else None
    if resolved_type is None and slot_to_type and isinstance(npc_slot, int) and npc_slot >= 0:
        resolved_type = slot_to_type.get(npc_slot)
    if resolved_type is not None:
        label = name or (npc_names or {}).get(resolved_type) or _NPC_NAMES.get(resolved_type)
        return f'{label}({resolved_type})' if label else f'npcType#{resolved_type}'
    if isinstance(npc_slot, int) and npc_slot >= 0:
        return f'npc#{npc_slot}'
    return None


def _buff_label(buff_id, buff_names=None):
    if not isinstance(buff_id, int) or buff_id <= 0:
        return None
    label = (buff_names or {}).get(buff_id) or _BUFF_NAMES.get(buff_id)
    return f'{label}({buff_id})' if label else f'buff#{buff_id}'


def _normalize_phase(phase):
    if not isinstance(phase, str) or not phase:
        return phase
    if re.fullmatch(r'shield-\d+', phase):
        return 'shield'
    return phase


def _build_slot_type_map(events):
    mapping = {}
    for ev in events:
        if ev.get('kind') == 'combat' and isinstance(ev.get('data'), dict):
            d = ev['data']
            slot, ntype = d.get('npc'), d.get('npcType')
            if isinstance(slot, int) and slot >= 0 and isinstance(ntype, int) and ntype > 0:
                mapping[slot] = ntype
        elif ev.get('kind') == 'boss-start' and isinstance(ev.get('data'), dict):
            d = ev['data']
            if isinstance(d.get('slot'), int) and isinstance(d.get('type'), int) and d['type'] > 0:
                mapping[d['slot']] = d['type']
    return mapping


def hurt_source_counts(events):
    """Return semantic Counter of hurt sources (projectile or NPC type) across boss-hurt or combat:hurt events."""
    slot_to_type = _build_slot_type_map(events)
    npc_names, proj_names, _ = _build_entity_names(events)
    boss_hurts = [e['data'] for e in events if e.get('kind') == 'boss-hurt' and isinstance(e.get('data'), dict)]
    counts = Counter()
    if boss_hurts:
        for d in boss_hurts:
            src = _proj_label(d.get('projectile'), d.get('projName'), proj_names) or _npc_label(
                d.get('npcType'), d.get('npc'), d.get('npcName'), slot_to_type, npc_names) or 'unknown'
            counts[src] += 1
        return counts
    for e in events:
        if e.get('kind') == 'combat' and isinstance(e.get('data'), dict) and e['data'].get('kind') == 'hurt':
            d = e['data']
            src = _proj_label(d.get('projectile'), d.get('projName'), proj_names) or _npc_label(
                d.get('npcType'), d.get('npc'), d.get('npcName'), slot_to_type, npc_names) or 'unknown'
            counts[src] += 1
    return counts


def format_rerun_cmd(report, case):
    """Preserve world, difficulty and extraMods so printed rerun commands are copy-paste accurate."""
    rerun_id = case.get('baseId') or case['id']
    base = {'model': '-Suite model -AllowOnline', 'protocol': '-Suite protocol',
            'soak': '-Soak', 'mp2': '-Suite mp2'}.get(case.get('suite'), '-Case ' + rerun_id)
    parts = ['./scripts/live-test.ps1', base]
    world = (report or {}).get('world')
    if world and world != '放松苔原':
        parts.append(f'-World "{world}"' if ' ' in world else f'-World {world}')
    diff = (report or {}).get('difficulty')
    if diff and diff != 'master':
        parts.append(f'-Difficulty {diff}')
    extra = [m['name'] for m in ((report or {}).get('extraMods') or []) if not m.get('autoDep') and m.get('name')]
    if extra:
        parts.append('-ExtraMods ' + ','.join(extra))
    return ' '.join(parts)


def _target_damage_line(combat_hits, slot_to_type, npc_names, limit=6):
    dmg_by_target = Counter()
    hits_by_target = Counter()
    for e in combat_hits:
        d = e['data']
        dmg = d.get('damage') or 0
        if dmg <= 0:
            continue
        lbl = _npc_label(d.get('npcType'), d.get('npc'), d.get('npcName'), slot_to_type, npc_names) or 'unknown'
        dmg_by_target[lbl] += dmg
        hits_by_target[lbl] += 1
    total = sum(dmg_by_target.values())
    if not dmg_by_target or total <= 0:
        return None
    parts = [f"{lbl}:{dmg}({round(100.0 * dmg / total)}%, {hits_by_target[lbl]}h)"
             for lbl, dmg in dmg_by_target.most_common(limit)]
    if len(dmg_by_target) > limit:
        parts.append(f"+{len(dmg_by_target) - limit} more")
    return '- Targets: ' + ' | '.join(parts)


def _adaptive_dps_line(combat_hits, t0, sec):
    if not combat_hits:
        return None
    bucket_s = 10 if sec <= 180 else (20 if sec <= 360 else 30)
    bucket_t = bucket_s * 60
    buckets = defaultdict(int)
    for e in combat_hits:
        dt = max(0, (e.get('tick', t0) - t0)) if isinstance(e.get('tick'), int) else 0
        buckets[dt // bucket_t] += e['data'].get('damage', 0)
    if not buckets:
        return None
    seg_parts = [f"{b * bucket_s}-{(b + 1) * bucket_s}s:{round(buckets[b] / float(bucket_s))}" for b in sorted(buckets)]
    return f'- DPS/{bucket_s}s: ' + ' | '.join(seg_parts)


def _boss_tactical_view(case, events):
    base_id = case.get('baseId') or case.get('id', '')
    boss_m = next((e['data'] for e in reversed(events) if e.get('kind') == 'boss-metrics' and isinstance(e.get('data'), dict)), None)
    boss_states = [e for e in events if e.get('kind') == 'boss-state' and isinstance(e.get('data'), dict)]
    boss_hurts = [e for e in events if e.get('kind') == 'boss-hurt' and isinstance(e.get('data'), dict)]
    if not boss_m and not boss_states and not boss_hurts and not base_id.startswith('boss-'):
        return []
    lines = []
    npc_names, proj_names, buff_names = _build_entity_names(events)
    slot_to_type = _build_slot_type_map(events)
    t0 = next((e['tick'] for e in events if e.get('kind') == 'before' and isinstance(e.get('tick'), int)),
              events[0]['tick'] if events and isinstance(events[0].get('tick'), int) else 0)
    elapsed_ticks = (boss_m.get('elapsedTicks') if boss_m else None) or case.get('ticks') or 0
    sec = elapsed_ticks / 60.0 if isinstance(elapsed_ticks, (int, float)) and elapsed_ticks > 0 else 0.0
    combat_hits = [e for e in events if e.get('kind') == 'combat' and isinstance(e.get('data'), dict)
                   and e['data'].get('kind') in ('item-hit', 'projectile-hit') and (e['data'].get('damage') or 0) > 0]
    attack_inputs = sum(1 for e in events if e.get('kind') == 'combat' and isinstance(e.get('data'), dict)
                        and e['data'].get('kind') == 'attack-input')
    if boss_m:
        body = boss_m.get('bodyDamage', 0)
        sec_dmg = boss_m.get('secondDamage', 0)
        hand = boss_m.get('handDamage', 0)
        dot = (boss_m.get('dotDamage') or 0) + (boss_m.get('secondDotDamage') or 0)
        env = (boss_m.get('envDamage') or 0) + (boss_m.get('secondEnvDamage') or 0)
        star = (boss_m.get('starDamage') or 0) + (boss_m.get('secondStarDamage') or 0)
        init_hp = boss_m.get('initialLife') or 0
        init_hp2 = boss_m.get('secondInitialLife') or 0
        total_boss_dmg = body + sec_dmg
        bits = [f"body={body}"]
        if sec_dmg:
            bits.append(f"second={sec_dmg}")
        bits.append(f"hand={hand}")
        if dot:
            bits.append(f"dot={dot}")
        if env:
            bits.append(f"env={env}")
        if star:
            bits.append(f"star={star}")
        if init_hp > 0:
            ratio = round(100.0 * (total_boss_dmg + dot) / max(1, init_hp + init_hp2 - star), 1)
            bits.append(f"primaryRatio={ratio}%")
        if sec > 0:
            bits.append(f"dur={sec:.1f}s")
            bits.append(f"bodyDps={(total_boss_dmg + dot) / sec:.1f}")
            hits_n = boss_m.get('bossHits') or len(combat_hits)
            if hits_n:
                bits.append(f"hits/s={hits_n / sec:.2f}")
            shots = boss_m.get('bossShots') or attack_inputs
            if shots and shots > 2:
                bits.append(f"inputs/s={shots / sec:.2f}")
            if boss_m.get('firingPct') is not None:
                bits.append(f"fire={boss_m['firingPct']}%")
            turns = boss_m.get('turns')
            if isinstance(turns, int):
                bits.append(f"turns={turns} ({turns / (sec / 60.0):.1f}/min)")
        if boss_m.get('zeroInputPct') is not None:
            bits.append(f"zero_LRJ={boss_m['zeroInputPct']}%")
        if boss_m.get('jumpLockTicks'):
            bits.append(f"jumpLock={boss_m['jumpLockTicks']}t")
        if boss_m.get('controllerDeaths'):
            bits.append(f"ctrlDeaths={boss_m['controllerDeaths']}")
        lines.append('- Boss Tactical: ' + ' | '.join(bits))
    elif combat_hits and sec > 0:
        total_dmg = sum(e['data'].get('damage', 0) for e in combat_hits)
        lines.append(f"- Boss Tactical: hits={len(combat_hits)} | dmg={total_dmg} | dur={sec:.1f}s | dps={total_dmg / sec:.1f}")
    # Spatial & mobility profile + potion timings (1-line instant diagnosis)
    if boss_states:
        xs = [s['data']['x'] for s in boss_states if isinstance(s['data'].get('x'), (int, float))]
        ys = [s['data']['y'] for s in boss_states if isinstance(s['data'].get('y'), (int, float))]
        vxs = [abs(s['data']['vx']) for s in boss_states if isinstance(s['data'].get('vx'), (int, float))]
        wings = [s['data']['wing'] for s in boss_states if isinstance(s['data'].get('wing'), (int, float))]
        g_flags = [bool(s['data']['ground']) for s in boss_states if 'ground' in s['data']]
        a_flags = [bool(s['data']['asphalt']) for s in boss_states if 'asphalt' in s['data']]
        mob = []
        if xs and ys:
            mob.append(f"x=[{min(xs):.1f}..{max(xs):.1f}] y=[{min(ys):.1f}..{max(ys):.1f}]")
        if g_flags:
            gpct = round(100.0 * sum(g_flags) / len(g_flags))
            asph = f" (asphalt={round(100.0 * sum(a_flags) / len(a_flags))}%)" if any(a_flags) else ''
            mob.append(f"ground={gpct}%{asph}")
        if vxs:
            mob.append(f"maxVx={max(vxs):.1f}")
        if wings:
            mob.append(f"avgWing={sum(wings) / len(wings):.0f}")
        potion_times = [round(max(0, (e.get('tick', t0) - t0)) / 60.0, 1) for e in events
                        if e.get('kind') == 'reply' and isinstance(e.get('data'), str) and '治疗药水' in e['data']]
        if potion_times:
            mob.append('potions@' + ','.join(f'{pt}s' for pt in potion_times))
        if mob:
            lines.append('- Mobility: ' + ' | '.join(mob))
        # Phase breakdown (chronological, summing actual contiguous sample spans, normalizing legacy shield-NN tags)
        phase_order = []
        phase_ticks = defaultdict(float)
        for idx_s, s in enumerate(boss_states):
            ph = _normalize_phase(s['data'].get('phase'))
            a0 = s['data'].get('age')
            if not ph or not isinstance(a0, (int, float)):
                continue
            if ph not in phase_ticks:
                phase_order.append(ph)
            nxt = boss_states[idx_s + 1]['data'].get('age') if idx_s + 1 < len(boss_states) else None
            dt = (nxt - a0) if isinstance(nxt, (int, float)) and nxt > a0 else 24.0
            phase_ticks[ph] += dt
        if len(phase_order) > 1:
            ph_hurts = defaultdict(list)
            for h in boss_hurts:
                ph = _normalize_phase(h['data'].get('phase')) or 'p1'
                ph_hurts[ph].append(h['data'].get('damage', 0))
            ph_bits = []
            for ph in phase_order:
                dur_s = max(0.0, phase_ticks[ph] / 60.0)
                hl = ph_hurts.get(ph, [])
                ph_bits.append(f"{ph}:{dur_s:.1f}s hurts={len(hl)}({sum(hl)}hp)")
            lines.append('- Phases: ' + ' | '.join(ph_bits))
    # Survival / debuff diagnostic alerts
    alerts = []
    if boss_m and boss_m.get('missedHealTicks'):
        mh = boss_m['missedHealTicks']
        mh_cd = boss_m.get('missedHealCtrlDeadTicks') or 0
        alerts.append(f"missedHeal={mh}t" + (f" (ctrlDead={mh_cd}t)" if mh_cd else ''))
    else:
        before_max = ((case.get('before') or {}).get('max') or (case.get('after') or {}).get('max') or 0)
        low_unhealed = [h['data'] for h in boss_hurts
                        if h['data'].get('potionCd') == 0 and (h['data'].get('potions') or 0) > 0
                        and before_max > 0 and (h['data'].get('life') or before_max) * 100 <= before_max * 45]
        if low_unhealed:
            cd_hits = sum(1 for d in low_unhealed if d.get('ctrlDead'))
            alerts.append(f"unhealedLowHpHurts={len(low_unhealed)}" + (f" (ctrlDead={cd_hits})" if cd_hits else ''))
    debuff_counts = Counter()
    for s in boss_states:
        for bid in s['data'].get('debuffs') or ():
            lbl = _buff_label(bid, buff_names)
            if lbl:
                debuff_counts[lbl] += 1
    if debuff_counts:
        alerts.append('debuffs=' + ', '.join(f'{k}×{v}' for k, v in debuff_counts.most_common(4)))
    if alerts:
        lines.append('- Alerts: ' + ' | '.join(alerts))
    # Per-target damage breakdown (distinguishes core vs hands vs eyes vs pillar mobs)
    target_line = _target_damage_line(combat_hits, slot_to_type, npc_names)
    if target_line and (len({e['data'].get('npcType') for e in combat_hits if e['data'].get('npcType')}) > 1 or (boss_m or {}).get('handDamage', 0) > 0):
        lines.append(target_line)
    # Adaptive segmented DPS (never silently drops fight tail after 180s)
    dps_line = _adaptive_dps_line(combat_hits, t0, sec)
    if dps_line:
        lines.append(dps_line)
    # Injury windows: categorize by BOTH projectile name/ID AND contact NPC type; show head + tail so death chain is always visible
    if boss_hurts:
        by_proj = Counter()
        by_npc = Counter()
        for e in boss_hurts:
            d = e['data']
            if (d.get('projectile') or 0) > 0:
                by_proj[_proj_label(d.get('projectile'), d.get('projName'), proj_names)] += 1
            else:
                lbl = _npc_label(d.get('npcType'), d.get('npc'), d.get('npcName'), slot_to_type, npc_names)
                if lbl:
                    by_npc[lbl] += 1
        parts = []
        if by_proj:
            parts.append('proj=' + ', '.join(f"{k}×{v}" for k, v in by_proj.most_common(6)))
        if by_npc:
            parts.append('contact=' + ', '.join(f"{k}×{v}" for k, v in by_npc.most_common(5)))
        lines.append(f"- Injuries ({len(boss_hurts)}): {' | '.join(parts) or 'recorded'}")

        def _fmt_hurt(e):
            d = e['data']
            inp = (('L' if d.get('L') else '') + ('R' if d.get('R') else '') +
                   ('J' if d.get('J') else '') + ('D' if d.get('D') else '')) or 'none'
            src = _proj_label(d.get('projectile'), d.get('projName'), proj_names) or _npc_label(
                d.get('npcType'), d.get('npc'), d.get('npcName'), slot_to_type, npc_names) or ''
            extra = f" src={src}" if src else ''
            if d.get('targetX') is not None and d.get('targetY') is not None:
                extra += f" boss=({d['targetX']},{d['targetY']})"
            if d.get('wing') is not None:
                extra += f" wing={d['wing']}"
            if d.get('potionCd') is not None:
                extra += f" cd={d['potionCd']}"
            if d.get('ctrlDead'):
                extra += ' ctrlDead'
            if d.get('debuffs'):
                db = ','.join(filter(None, (_buff_label(b, buff_names) for b in d['debuffs'][:3])))
                if db:
                    extra += f" db=[{db}]"
            if d.get('phase'):
                ph_lbl = _normalize_phase(d['phase'])
                prog = f"/{d['progress']}" if d.get('progress') is not None else ''
                extra += f" [{ph_lbl}{prog}]"
            return (f"  - +{d.get('age')}t -{d.get('damage')}hp (hp={d.get('life')}) "
                    f"pos=({d.get('x')},{d.get('y')}) v=({d.get('vx')},{d.get('vy')}) in={inp} range={d.get('range')} edge={d.get('edgeDist')}{extra}")

        if len(boss_hurts) <= 12:
            for e in boss_hurts:
                lines.append(_fmt_hurt(e))
        else:
            for e in boss_hurts[:6]:
                lines.append(_fmt_hurt(e))
            lines.append(f"  - …({len(boss_hurts) - 12} middle injuries omitted)")
            for e in boss_hurts[-6:]:
                lines.append(_fmt_hurt(e))
    else:
        raw_hurts = [e for e in events if e.get('kind') == 'combat' and isinstance(e.get('data'), dict)
                     and e['data'].get('kind') == 'hurt']
        if raw_hurts:
            pos_events = [e for e in events if e.get('kind') in ('boss-state', 'position') and isinstance(e.get('data'), dict)]
            by_src = Counter()
            for e in raw_hurts:
                d = e['data']
                lbl = _proj_label(d.get('projectile'), d.get('projName'), proj_names) or _npc_label(
                    d.get('npcType'), d.get('npc'), d.get('npcName'), slot_to_type, npc_names)
                if lbl:
                    by_src[lbl] += 1
            src_txt = ', '.join(f"{k}×{v}" for k, v in by_src.most_common(4))
            lines.append(f"- Injuries ({len(raw_hurts)}, correlated{', ' + src_txt if src_txt else ''}):")
            for e in raw_hurts[:8]:
                dt = (e.get('tick', t0) - t0) if isinstance(e.get('tick'), int) else 0
                d = e['data']
                near = min(pos_events, key=lambda p: abs(p.get('tick', 0) - e.get('tick', 0)), default=None) if pos_events else None
                ctx = ''
                if near and abs(near.get('tick', 0) - e.get('tick', 0)) <= 24:
                    nd = near['data']
                    if isinstance(nd.get('range'), (int, float)):
                        ctx = f" range={nd['range']:.1f}"
                    elif isinstance(nd.get('x'), (int, float)) and isinstance(nd.get('y'), (int, float)):
                        ctx = f" pos=({round(nd['x'] / 16, 1)},{round(nd['y'] / 16, 1)})"
                hp_bit = f" hp={d['life']}" if d.get('life') is not None else ''
                src_lbl = _proj_label(d.get('projectile'), d.get('projName'), proj_names) or _npc_label(
                    d.get('npcType'), d.get('npc'), d.get('npcName'), slot_to_type, npc_names)
                npc_bit = f" {src_lbl}" if src_lbl else ''
                lines.append(f"  - +{dt}t -{d.get('damage')}hp{hp_bit}{npc_bit}{ctx}")
            if len(raw_hurts) > 8:
                lines.append(f"  - …(+{len(raw_hurts) - 8} more injuries)")
    return lines


def _field_tactical_view(case, events):
    """Tactical summary for non-boss sustained combat/event suites (Moon events, Blood Moon guard, recovery)."""
    fields = [e['data'] for e in events if e.get('kind') == 'field' and isinstance(e.get('data'), dict)]
    guards = [e['data'] for e in events if e.get('kind') == 'guard-metrics' and isinstance(e.get('data'), dict)]
    if not fields and not guards:
        return []
    lines = []
    npc_names, proj_names, _ = _build_entity_names(events)
    slot_to_type = _build_slot_type_map(events)
    combat_hits = [e for e in events if e.get('kind') == 'combat' and isinstance(e.get('data'), dict)
                   and e['data'].get('kind') in ('item-hit', 'projectile-hit') and (e['data'].get('damage') or 0) > 0]
    if fields:
        last = fields[-1]
        bits = [f"wave={last.get('peakWave', last.get('waveNumber'))}",
                f"score={last.get('peakPoints', last.get('totalInvasionPoints'))}",
                f"hits={last.get('fieldHits')}", f"dmg={last.get('fieldDamage')}",
                f"hurt={last.get('fieldHurt')}", f"aiDeaths={last.get('fieldDeaths')}",
                f"ctrlDeaths={last.get('controllerDeaths')}", f"potions={last.get('potions')}"]
        if last.get('bossKills') is not None:
            bits.append(f"bossKills={last['bossKills']}")
        lines.append('- Field Tactical: ' + ' | '.join(bits))
        drops = Counter()
        for e in events:
            if e.get('kind') == 'moon-drop' and isinstance(e.get('data'), dict):
                drops[e['data'].get('Name') or f"item#{e['data'].get('item')}"] += e['data'].get('stack', 1)
        if drops:
            lines.append('- Event Drops: ' + ', '.join(f"{k}×{v}" for k, v in drops.most_common(6)))
    target_line = _target_damage_line(combat_hits, slot_to_type, npc_names)
    if target_line:
        lines.append(target_line)
    hurt_counts = hurt_source_counts(events)
    if hurt_counts:
        lines.append('- Field Hurts: ' + ', '.join(f"{k}×{v}" for k, v in hurt_counts.most_common(6)))
    return lines


def _route_tactical_view(case, events):
    base_id = case.get('baseId') or case.get('id', '')
    survey_evs = [e['data'] for e in events if e.get('kind') == 'survey' and isinstance(e.get('data'), dict)]
    if not survey_evs and case.get('suite') not in ('follow', 'movement', 'mobility') and not base_id.startswith(('survey-', 'follow-')):
        return []
    lines = []
    if survey_evs:
        last = survey_evs[-1]
        rec = last.get('receipt') if isinstance(last.get('receipt'), dict) else {}
        ev = last.get('evidence') if isinstance(last.get('evidence'), dict) else (rec.get('evidence') if isinstance(rec.get('evidence'), dict) else {})
        bits = []
        if rec.get('reasonCode') or rec.get('status'):
            bits.append(f"receipt={rec.get('status')}/{rec.get('reasonCode')}")
        for k in ('farthest', 'farthestTiles', 'scans', 'observations', 'legs', 'spent', 'miningAllocated', 'received', 'minedReceived', 'reason', 'lastFailure'):
            v = ev.get(k)
            if v is not None:
                bits.append(f"{k}={len(v)}" if isinstance(v, list) else f"{k}={v}")
        for k in ('maxDepth', 'oreCount', 'returned', 'recallUsed'):
            if last.get(k) is not None:
                bits.append(f"{k}={last[k]}")
        if bits:
            lines.append('- Exploration: ' + ' | '.join(bits))
    positions = [e['data'] for e in events if e.get('kind') == 'position' and isinstance(e.get('data'), dict)
                 and isinstance(e['data'].get('x'), (int, float)) and isinstance(e['data'].get('y'), (int, float))]
    if len(positions) < 3:
        positions = [dict(x=e['data']['x'], y=e['data']['y']) for e in events
                     if e.get('kind') == 'sample' and isinstance(e.get('data'), dict)
                     and isinstance(e['data'].get('x'), (int, float)) and isinstance(e['data'].get('y'), (int, float))]
    if len(positions) >= 3:
        stalls = Counter()
        for prev, cur in zip(positions, positions[1:]):
            if math.hypot(cur['x'] - prev['x'], cur['y'] - prev['y']) < 16.0:
                stalls[(round(cur['x'] / 16), round(cur['y'] / 16))] += 1
        hot = [(pt, cnt) for pt, cnt in stalls.most_common(3) if cnt >= 2]
        if hot:
            lines.append('- Stall Hotspots (tile): ' + ', '.join(f"({x},{y})×{c}" for (x, y), c in hot))
    blocks = Counter()
    for e in events:
        if e.get('kind') == 'sample' and isinstance(e.get('data'), dict):
            b = e['data'].get('MovementBlockedReason')
            if b:
                blocks[str(b)] += 1
    if blocks:
        lines.append('- Blocked Reasons: ' + ', '.join(f"{k}×{v}" for k, v in blocks.most_common(4)))
    return lines


def _baseline_delta_table(comparison):
    deltas = (comparison or {}).get('domainDelta') or {}
    if not deltas:
        return []
    lines = ['', '## 基线对照 Delta', '', '|用例|状态变化|核心指标变化 (本轮 vs 基线)|', '|---|---|---|']
    for cid, entry in sorted(deltas.items()):
        st = entry.get('status', '-')
        parts = []
        for k, pair in (entry.get('metrics') or {}).items():
            old_v, new_v, diff = pair['old'], pair['new'], pair['delta']
            sign = '+' if diff > 0 else ''
            parts.append(f"{k}: {old_v}→{new_v} ({sign}{diff})")
        lines.append(f"|{cid}|{st}|{', '.join(parts) or '-'}|")
    return lines


def _metrics_table(results):
    rows = [(r['id'], r['status'], r['metrics']) for r in results if isinstance(r.get('metrics'), dict)]
    if not rows:
        return []
    lines = ['', '## 关键指标', '', '|用例|状态|类型|指标|', '|---|---|---|---|']
    for cid, status, m in rows:
        kind = m.get('kind', '-')
        parts = [f'{k}={v}' for k, v in m.items() if k != 'kind' and v is not None]
        lines.append(f"|{cid}|{status}|{kind}|{', '.join(parts)}|")
    return lines


def _bag_counts(snap):
    counts = Counter()
    for item in (snap or {}).get('bag') or []:
        if isinstance(item, dict) and 'type' in item and 'stack' in item:
            counts[item['type']] += item['stack']
    return counts


def _state_diff(case, events):
    before = case.get('before') or next((e.get('data') for e in events if e.get('kind') == 'before'), None)
    after = case.get('after')
    if not isinstance(after, dict):
        return []
    parts = []
    if isinstance(before, dict):
        if before.get('life') != after.get('life') or before.get('max') != after.get('max'):
            parts.append(f"HP {before.get('life')}/{before.get('max')}→{after.get('life')}/{after.get('max')}")
        else:
            parts.append(f"HP {after.get('life')}/{after.get('max')}")
        if all(isinstance(d.get(k), (int, float)) for d in (before, after) for k in ('tileX', 'tileY')):
            dx = after['tileX'] - before['tileX']
            dy = after['tileY'] - before['tileY']
            parts.append(f"pos ({before['tileX']:.1f},{before['tileY']:.1f})→({after['tileX']:.1f},{after['tileY']:.1f}) [Δ{dx:+.1f},{dy:+.1f}]")
        if before.get('StopRevision') != after.get('StopRevision'):
            parts.append(f"stopRev {before.get('StopRevision')}→{after.get('StopRevision')}")
        b_bag, a_bag = _bag_counts(before), _bag_counts(after)
        bag_diffs = []
        for item_id in sorted(b_bag.keys() | a_bag.keys()):
            if b_bag[item_id] != a_bag[item_id]:
                bag_diffs.append(f"#{item_id}:{b_bag[item_id]}→{a_bag[item_id]}")
        if bag_diffs:
            parts.append('bag ' + ', '.join(bag_diffs[:6]) + ('…' if len(bag_diffs) > 6 else ''))
    else:
        parts.append(f"HP {after.get('life')}/{after.get('max')}")
        if isinstance(after.get('tileX'), (int, float)) and isinstance(after.get('tileY'), (int, float)):
            parts.append(f"pos ({after['tileX']:.1f},{after['tileY']:.1f})")
    if after.get('dead'):
        parts.append('DEAD')
    if after.get('Activity'):
        parts.append(f"act={after['Activity']}")
    if after.get('CurrentGoalId'):
        parts.append(f"goal={after['CurrentGoalId']}")
    if after.get('intent') and after.get('intent') != 'none':
        parts.append(f"intent={after['intent']}")
    if after.get('damage') or after.get('enemyLife') is not None:
        parts.append(f"dmg={after.get('damage', 0)} enemyHP={after.get('enemyLife')}")
    return parts


def _dedupe_replies(text, limit=6):
    lines = [line.strip() for line in (text or '').splitlines() if line.strip()]
    if not lines:
        return []
    counts = Counter(lines)
    seen, out = set(), []
    for line in lines:
        if line in seen:
            continue
        seen.add(line)
        snippet = line[:140] + ('…' if len(line) > 140 else '')
        out.append(f'{snippet} (×{counts[line]})' if counts[line] > 1 else snippet)
        if len(out) >= limit:
            remaining = len(counts) - len(out)
            if remaining > 0:
                out.append(f'…(+{remaining} more distinct replies)')
            break
    return out


_PIVOTAL_KINDS = {
    'before', 'received', 'accepted', 'stage', 'proposal', 'reply', 'work-start', 'fault',
    'boss-start', 'boss-metrics', 'guard-metrics', 'survey', 'special-receipt', 'growth-receipt',
    'terrain-change', 'wet', 'bite', 'host-result', 'intent-arrival', 'spawn', 'before-resume',
    'before-exit', 'after-reconnect', 'result'
}


def _timeline_slice(events, limit=15):
    if not events:
        return []
    t0 = events[0].get('tick', 0)
    has_boss_hurt = any(e.get('kind') == 'boss-hurt' for e in events)
    rows = []
    combat_inputs = 0
    combat_hits = 0
    combat_hurt_total = 0
    combat_hurts = []
    first_hit = last_hit = None
    last_stage_sig = None
    for ev in events:
        kind = ev.get('kind')
        dt = (ev.get('tick') - t0) if isinstance(ev.get('tick'), int) and isinstance(t0, int) else 0
        data = ev.get('data')
        if kind == 'combat' and isinstance(data, dict):
            ck = data.get('kind')
            if ck == 'attack-input':
                combat_inputs += 1
            elif ck in ('item-hit', 'projectile-hit'):
                combat_hits += 1
                item = f"+{dt}t combat:{ck} dmg={data.get('damage')} npc={data.get('npcType')} after={data.get('targetLifeAfter')}"
                if first_hit is None:
                    first_hit = item
                last_hit = item
            elif ck in ('hurt', 'death', 'respawn'):
                combat_hurt_total += 1
                if not (has_boss_hurt and ck == 'hurt'):
                    bits = [f"{k}={data[k]}" for k in ('damage', 'life', 'npc', 'victim') if data.get(k) is not None]
                    combat_hurts.append(f"+{dt}t combat:{ck} " + ' '.join(bits))
            continue
        if kind not in _PIVOTAL_KINDS:
            continue
        if kind == 'before':
            summary = f"HP={data.get('life')}/{data.get('max')} x={data.get('tileX'):.1f}" if isinstance(data, dict) and isinstance(data.get('tileX'), (int, float)) else ''
        elif kind == 'received' and isinstance(data, dict):
            summary = f"seq={data.get('sequence')} text={data.get('text')!r}"
        elif kind == 'stage' and isinstance(data, dict):
            sig = (data.get('goal'), data.get('intent'), data.get('activity'))
            if sig == last_stage_sig:
                continue
            last_stage_sig = sig
            summary = f"goal={data.get('goal')} intent={data.get('intent')} act={data.get('activity')} ctrl={data.get('controls')}"
        elif kind == 'reply':
            s = str(data).strip()
            summary = s[:100] + ('…' if len(s) > 100 else '')
        elif kind == 'result' and isinstance(data, dict):
            summary = f"{data.get('status')} {data.get('reason') or ''}".strip()
        else:
            raw = json.dumps(data, ensure_ascii=False)
            summary = raw[:120] + ('…' if len(raw) > 120 else '')
        rows.append(f'+{dt}t {kind}: {summary}'.rstrip(': '))
    if combat_inputs or combat_hits or combat_hurt_total:
        combat_note = f"combat summary: inputs={combat_inputs}, hits={combat_hits}, hurts/deaths={combat_hurt_total}"
        insert_at = max(0, len(rows) - 1)
        extras = [combat_note]
        if first_hit:
            extras.append(first_hit)
        if last_hit and last_hit != first_hit:
            extras.append(last_hit)
        extras.extend(combat_hurts[:3])
        rows[insert_at:insert_at] = extras
    if len(rows) > limit:
        head = limit // 2
        tail = limit - head - 1
        rows = rows[:head] + [f'…({len(rows) - head - tail} events omitted)'] + rows[-tail:]
    return rows


_SERVER_NOISE_RE = re.compile(
    r'^(?:正在加载世界数据|正在安置液体|查找模组|加载程序集|初始化|自动加载中|增容中|特殊调整内容|完成最后步骤|添加合成配方|键入“帮助”|泰拉瑞亚服务器)'
)


def _log_tail_notes(folder, limit=15, include_client_tail=False):
    if not folder:
        return []
    notes = []
    for name in ('server-reload.log', 'server.log'):
        path = folder / name
        if not path.is_file():
            continue
        lines = [line.strip() for line in path.read_text('utf8', errors='replace').splitlines()
                 if line.strip() and not _SERVER_NOISE_RE.match(line.strip())]
        if lines:
            notes.append((name, [s[:160] for s in lines[-limit:]]))
            break
    client_errs = []
    for name in ('client.log', 'client2.log'):
        path = folder / name
        if not path.is_file():
            continue
        raw_lines = [line.strip() for line in path.read_text('utf8', errors='replace').splitlines() if line.strip()]
        for line in raw_lines:
            if ('/ERROR]' in line or 'Exception:' in line) and 'Finding Mods' not in line:
                client_errs.append(f'{name}: {line[:160]}')
        if include_client_tail and raw_lines:
            tail = [s[:160] for s in raw_lines[-10:] if not _SERVER_NOISE_RE.match(s)]
            if tail:
                notes.append((name, tail))
    if client_errs:
        notes.append(('client-errors', client_errs[-6:]))
    return notes


def _assistance_lines(cases):
    lines = []
    for case in cases:
        a = case.get('interaction', {}).get('assistance')
        if not a or not (case.get('setup') == 'boss' or a['reissues'] or a['fixtureActions'] or
                         a['autoRecoveries'] is not None):
            continue
        lines.append(f"- {case['id']} · {a['mode']} · initial={a['initialInstructions']} "
                     f"reissues={a['reissues']} other={a['otherFollowups']} fixtureActions={a['fixtureActions']} "
                     f"accepted={a['accepted']} rejected={a['rejected']} goal={a['originalGoal']}"
                     + (f" outsideDispatch={a['outsideDispatch']}" if a['outsideDispatch'] is not None else '')
                     + (" autonomousExecution=true" if a['autonomousExecution'] else '')
                     + (f" recovery(auto/assisted)={a['autoRecoveries']}/{a['assistedRecoveries']}"
                        if a['autoRecoveries'] is not None else ''))
    return lines


def render_brief(report, traces, client_rows=None, case_ids=None, folder=None, view='auto'):
    """Render an ultra-compact token-efficient summary & failure diagnosis."""
    by_case = defaultdict(list)
    for ev in traces or []:
        if ev and 'id' in ev:
            by_case[ev['id']].append(ev)
    results = report.get('results') or []
    wanted = set(case_ids) if case_ids else None
    scoped = [r for r in results if not wanted or r['id'] in wanted or r.get('baseId') in wanted]
    enriched_scoped = [dict(r, metrics=r.get('metrics') or _domain_metrics(r, by_case[r['id']])) for r in scoped]
    clients = defaultdict(list)
    for event in client_rows or []:
        if event and 'id' in event:
            clients[event['id']].append(event)
    for row in enriched_scoped:
        if 'assistance' not in row.get('interaction', {}):
            row['interaction'] = interaction_metrics(row, by_case[row['id']], clients[row['id']])
    run_id = report.get('runId') or report.get('start', 'unknown')
    build_info = 'cached' if report.get('buildCached') else (f"{report['buildSeconds']}s" if report.get('buildSeconds') is not None else 'n/a')
    commit = (report.get('commit') or '')[:7]
    pkg_sha = (report.get('sha256') or '')[:12]
    src_sha = (report.get('sourceHash') or '')[:12]
    fp_bit = f" · tmod={pkg_sha}" + (f" src={src_sha}" if src_sha else '') if pkg_sha else ''
    summary = report.get('summary') or {}
    summary_str = ', '.join(f'{k}={v}' for k, v in summary.items())
    lines = [
        f"# Brief {run_id} | {summary_str or 'empty'} | {report.get('seconds')}s (build {build_info}) | {commit}",
        f"World: {report.get('world')}/{report.get('player')} · difficulty={report.get('difficulty', 'master')} · transport={report.get('transport', 'off')} · truncated={bool(report.get('truncated'))}{fp_bit}"
    ]
    timings = report.get('timings')
    if isinstance(timings, dict) and any(timings.get(k) is not None for k in ('compile', 'boot', 'serverReady', 'join', 'run', 'report')):
        t_parts = [f"{k}={timings[k]}s" for k in ('compile', 'boot', 'serverReady', 'join', 'run', 'report') if timings.get(k) is not None]
        if report.get('bootRetries'):
            t_parts.append(f"bootRetries={report['bootRetries']}")
        lines.append('Timings: ' + ' · '.join(t_parts))
    elif report.get('bootRetries'):
        lines.append(f"BootRetries: {report['bootRetries']} ({'; '.join(report.get('bootRetryReasons') or [])})")
    if report.get('extraMods'):
        lines.append('ExtraMods: ' + ', '.join(f"{m['name']} {m['version']}{'(dep)' if m.get('autoDep') else ''}" for m in report['extraMods']))
    if isinstance(report.get('checkpointWorld'), dict):
        cp = report['checkpointWorld']
        lines.append(f"CheckpointWorld: {cp.get('name')} (verified={cp.get('verified')}, wld={(cp.get('wldSha256') or '')[:12]}, twld={(cp.get('twldSha256') or '')[:12]})")
    if wanted:
        matched_keys = {r['id'] for r in scoped} | {r.get('baseId') for r in scoped if r.get('baseId')}
        missing = sorted(wanted - matched_keys)
        if missing:
            lines.append(f"Not in run: {', '.join(missing)}")
    for case in scoped:
        if case['status'] not in ('PASS', 'SKIP'):
            lines.append(f"{case['id']} · {reason_code(case, by_case[case['id']])}")
    lines.extend(_assistance_lines(enriched_scoped))
    non_pass = [r for r in enriched_scoped if r.get('status') != 'PASS']
    repeat_rows = report.get('repeatSummary') or _repeat_summary(enriched_scoped)
    if not non_pass and not wanted:
        lines.append(f"All {len(enriched_scoped)} cases passed. Full report: report.md")
        lines.extend(_repeat_table(repeat_rows))
        lines.extend(_baseline_delta_table(report.get('comparison')))
        lines.extend(_metrics_table(enriched_scoped))
        return '\n'.join(lines) + '\n'

    targets = enriched_scoped if wanted else non_pass
    collapsed_groups = defaultdict(list)
    detailed = []
    for r in targets:
        status = r.get('status')
        if not wanted and status in ('BLOCKED', 'SKIP'):
            key = (status, r.get('phase'), (r.get('reason') or '').splitlines()[0] if r.get('reason') else '')
            collapsed_groups[key].append(r)
            if len(collapsed_groups[key]) == 1:
                detailed.append(r)
        else:
            detailed.append(r)

    if not wanted:
        passed_n = sum(r.get('status') == 'PASS' for r in enriched_scoped)
        if passed_n:
            lines.append(f"Passed: {passed_n} | Non-pass: {len(non_pass)}")
    for r in detailed:
        cid = r['id']
        ev = by_case[cid]
        reason = (r.get('reason') or '').splitlines()[0][:200] if r.get('reason') else ''
        ticks = r.get('ticks') if r.get('ticks') is not None else 'cross-session'
        lines.append('')
        lines.append(f"### {r.get('status')} {cid} ({r.get('suite')}, {r.get('entry')}, {r.get('phase')}, {ticks} ticks)")
        if reason:
            lines.append(f"- Reason: {reason}")
        pending = r.get('pending')
        if pending and pending not in reason:
            lines.append(f"- Pending: {pending}")
        state = _state_diff(r, ev)
        if state:
            lines.append('- State: ' + ' | '.join(state))
        m = r.get('metrics')
        if m:
            m_parts = [f'{k}={v}' for k, v in m.items() if k != 'kind' and v is not None]
            lines.append(f"- Metrics ({m.get('kind')}): " + ', '.join(m_parts))
        if view in ('auto', 'boss', 'all'):
            lines.extend(_boss_tactical_view(r, ev))
            lines.extend(_field_tactical_view(r, ev))
        if view in ('auto', 'route', 'all'):
            lines.extend(_route_tactical_view(r, ev))
        rep_lines = _dedupe_replies(r.get('replies'))
        if rep_lines:
            lines.append('- Replies: ' + ' / '.join(rep_lines))
        timeline = _timeline_slice(ev)
        if timeline:
            lines.append('- Timeline:')
            lines.extend(f'  - {row}' for row in timeline)
        lines.append(f"- Rerun: `{format_rerun_cmd(report, r)}`")
        if not wanted and r.get('status') in ('BLOCKED', 'SKIP'):
            key = (r.get('status'), r.get('phase'), (r.get('reason') or '').splitlines()[0] if r.get('reason') else '')
            siblings = [x['id'] for x in collapsed_groups[key][1:]]
            if siblings:
                lines.append(f"- Collapsed {len(siblings)} identical {r.get('status')}: {', '.join(siblings)}")

    if report.get('runtimeExceptions'):
        lines.append('')
        lines.append('### Runtime Exceptions')
        for g in report['runtimeExceptions']:
            cases_txt = ', '.join(f'{k}×{v}' for k, v in (g.get('cases') or {}).items())
            lines.append(f"- {g.get('side')} {g.get('exception')} ×{g.get('count')} @ {g.get('frame')} ({cases_txt or 'unassigned'})")
    boot_or_fatal = (bool(report.get('bootRetries')) or
                     report.get('phase') in ('startup', 'join', 'join-visitor') or
                     any(r.get('status') in ('TIMEOUT', 'BLOCKED', 'ERROR') for r in non_pass))
    if folder and boot_or_fatal:
        for label, tail_lines in _log_tail_notes(folder, include_client_tail=report.get('phase') in ('startup', 'join', 'join-visitor') or bool(report.get('bootRetries'))):
            lines.append('')
            lines.append(f'### Log Tail ({label})')
            lines.extend(f'- {s}' for s in tail_lines)
    lines.extend(_repeat_table(repeat_rows))
    lines.extend(_baseline_delta_table(report.get('comparison')))
    lines.extend(_metrics_table(enriched_scoped))
    return '\n'.join(lines) + '\n'


def _version(report):
    match = re.search(r'Starting tModLoader client (\S+)', report.get('client') or '')
    return match[1] if match else None


def _compare(report, baseline):
    old = {r['id']: r for r in baseline['results']}
    new = {r['id']: r for r in report['results']}
    missing = old.keys() - new.keys()
    removed = missing - set(report['catalogIds']) if 'catalogIds' in report else set()
    source = report.get('sourceHash') or report.get('sha256')
    same_source = bool(source and source == (baseline.get('sourceHash') or baseline.get('sha256')))
    same_env = bool(_version(report) and _version(report) == _version(baseline) and
                    all(report.get(k) is not None and report[k] == baseline.get(k)
                        for k in ('os', 'world', 'player', 'terraria', 'online', 'tml')) and
                    (report.get('extraMods') or []) == (baseline.get('extraMods') or []))
    compare = dict(baseline=baseline.get('start'), baselineCount=len(old), added=sorted(new.keys() - old.keys()),
                   removed=sorted(removed), unselected=sorted(missing - removed), regressions=[], recovered=[],
                   persistent=[], reasonChanged=[], unstableCandidates=[], statusChanges={}, metricDelta={},
                   domainDelta={}, sameSource=same_source, sameEnvironment=same_env)
    if all(isinstance(r.get('seconds'), (int, float)) for r in (report, baseline)):
        compare['secondsDelta'] = round(report['seconds'] - baseline['seconds'], 2)
    for name in sorted(old.keys() & new.keys()):
        a, b = old[name], new[name]
        pair = a['status'], b['status']
        same_case = all(a.get(k) == b.get(k) for k in ('suite', 'setup', 'command', 'entry', 'limit', 'expect'))
        if pair[0] != pair[1]:
            compare['statusChanges'][name] = list(pair)
            if same_env and same_source and same_case and set(pair) <= {'PASS', 'FAIL', 'TIMEOUT', 'INCONCLUSIVE'}:
                compare['unstableCandidates'].append(name)
        if pair == ('PASS', 'FAIL'):
            compare['regressions'].append(name)
        if pair == ('FAIL', 'PASS'):
            compare['recovered'].append(name)
        if pair == ('FAIL', 'FAIL'):
            compare['persistent'].append(name)
            if any(a.get(k) != b.get(k) for k in ('phase', 'reason')):
                compare['reasonChanged'].append(name)
        if pair == ('PASS', 'PASS') and same_case and same_env and same_source:
            left, right = _metrics(a), _metrics(b)
            compare['metricDelta'][name] = {k: round(right[k] - left[k], 3) for k in left if
                                             all(isinstance(v[k], (int, float)) for v in [left, right])}
        am, bm = a.get('metrics') or {}, b.get('metrics') or {}
        num_delta = {}
        for k in _REPEAT_KEYS:
            ov = a.get('ticks') if k == 'ticks' else am.get(k)
            nv = b.get('ticks') if k == 'ticks' else bm.get(k)
            if isinstance(ov, (int, float)) and isinstance(nv, (int, float)) and not isinstance(ov, bool) and not isinstance(nv, bool):
                if ov != nv:
                    num_delta[k] = dict(old=ov, new=nv, delta=round(nv - ov, 2))
        if pair[0] != pair[1] or num_delta:
            compare['domainDelta'][name] = dict(status=f"{pair[0]}→{pair[1]}" if pair[0] != pair[1] else pair[1],
                                                metrics=num_delta)
    for row in report.get('repeatSummary') or []:
        bid = row['baseId']
        if bid not in old or bid in compare['domainDelta']:
            continue
        a = old[bid]
        am = a.get('metrics') or {}
        num_delta = {}
        for k, st in (row.get('stats') or {}).items():
            ov = a.get('ticks') if k == 'ticks' else am.get(k)
            nv = st.get('median')
            if isinstance(ov, (int, float)) and isinstance(nv, (int, float)) and not isinstance(ov, bool) and not isinstance(nv, bool):
                if ov != nv:
                    num_delta[k] = dict(old=ov, new=nv, delta=round(nv - ov, 2))
        compare['domainDelta'][f"{bid} (med×{row['total']})"] = dict(
            status=f"{a['status']}→{row['passed']}/{row['total']} PASS",
            metrics=num_delta)
    return compare


def enrich(report, traces, folder, baseline=None):
    """Add derived observations in place without writing to an existing run."""
    by_case = defaultdict(list)
    for event in traces:
        by_case[event['id']].append(event)
    clients, report['invalidClientEvents'] = _client_events(folder)
    report['runtimeExceptions'] = _correlate(report.get('diagnostics', {}), by_case)
    report['manual'] = MANUAL
    results = report['results']
    groups, matrix = defaultdict(list), defaultdict(Counter)
    old = (baseline or {}).get('results', [])
    known = {case['id'] for case in old}
    for case in old:
        matrix[case['suite']]['baseline'] += 1
    for case in results:
        name = case['id']
        row = matrix[case['suite']]
        row[case['status']] += 1
        row['selected'] += 1
        if baseline and name not in known:
            row['added'] += 1
        case['reasonCode'] = reason_code(case, by_case[name])
        if group := _group(case):
            groups[group].append(name)
        events = by_case[name]
        case['interaction'] = interaction_metrics(case, events, clients[name])
        case['mirror'] = _mirror(events, clients[name])
        metrics = _domain_metrics(case, events)
        if metrics:
            case['metrics'] = metrics
    report['coverage'] = dict(matrix)
    report['issueGroups'] = dict(groups)
    repeat_rows = _repeat_summary(results)
    if repeat_rows:
        report['repeatSummary'] = repeat_rows
    lines = ['', '## 领域矩阵', '', '用例数只表示本次选集。对照和新增按报告中的场景编号统计。', '',
             '|领域|对照|新增|本轮|' + '|'.join(STATUS) + '|', '|' + '---|' * (4 + len(STATUS))]
    for suite, row in sorted(matrix.items()):
        previous = f"{row['baseline']}|{row['added']}" if baseline else '—|—'
        lines.append(f"|{suite}|{previous}|{row['selected']}|" + '|'.join(str(row[s]) for s in STATUS) + '|')
    lines.extend(_repeat_table(repeat_rows))
    lines.extend(_metrics_table(results))
    if baseline:
        diff = report['comparison'] = _compare(report, baseline)
        lines += ['', '## 基线对照', '', f"对照运行 {diff['baseline']}。整轮耗时差 {diff.get('secondsDelta', '未知')} 秒。"
                  '差值按本轮减去对照轮计算。只有版本、源码、环境和用例条件相同时才列出通过项的度量差值，单轮差值不证明性能变化。']
        for key, label in [('regressions', '通过转失败'), ('recovered', '失败转通过'), ('persistent', '持续失败'),
                           ('reasonChanged', '失败阶段或原因变化'), ('unstableCandidates', '同条件波动待复查'),
                           ('added', '对照集中未出现'), ('removed', '从清单移除'), ('unselected', '本轮未选')]:
            lines.append(f"- {label} {len(diff[key])} 项 " + '、'.join(diff[key]))
        lines.extend(_baseline_delta_table(diff))
    lines += ['', '## 按观察阶段归组', '', '同组现象可能相关，不能据此认定共同根因。']
    for group, names in groups.items():
        lines.append(f"- {group} {len(names)} 项 " + '、'.join(names))
    if report['runtimeExceptions']:
        lines += ['', '## 运行时异常', '', '按本机时间窗口关联，保留原判定。时间重合不能证明因果关系。']
        for group in report['runtimeExceptions']:
            cases = '、'.join(f'{name} ×{count}' for name, count in group['cases'].items())
            lines.append(f"- {group['side']} {group['exception']} ×{group['count']} · {group['frame']} · {cases} · 未定位 {group['unassigned']}")
    lines += ['', '## 交互和展示边界', '',
              'JSON 的 interaction 按实际收包统计轮数与确认。重复问题由相同提示估计。serverDecisionMs 包含服务端分发，hostPendingMs 包含宿主排队。缺少对应事件的时延保持空值。镜像差值只取相同服务端 Tick。',
              '真人保留项包括' + '、'.join(MANUAL) + '。', '']
    lines.extend(_assistance_lines(results))
    lines += ['', '## 场景明细', '']
    return lines


def _parse_window_spec(spec):
    """Parse '1500..1950', '1500-1950', or '25s..35s' into (start_age, end_age) in ticks."""
    m = re.fullmatch(r'\s*([0-9]+(?:\.[0-9]+)?)(s|t)?\s*(?:\.\.|-)\s*([0-9]+(?:\.[0-9]+)?)(s|t)?\s*', str(spec or ''))
    if not m:
        raise ValueError(f'Invalid window spec (expected e.g. 1500..1950 or 25s..35s): {spec}')
    a = float(m.group(1)) * (60.0 if m.group(2) == 's' else 1.0)
    b = float(m.group(3)) * (60.0 if m.group(4) == 's' else 1.0)
    if b < a:
        a, b = b, a
    return int(round(a)), int(round(b))


def render_window(report, traces, case_id=None, window=None, around_injury=None, tail_seconds=None, limit=120):
    """Render a chronological trace slice for any case (boss, battle, movement, survey, storage, mp2)."""
    results = report.get('results') or []
    if case_id:
        target = next((r for r in results if r['id'] == case_id or r.get('baseId') == case_id), None)
        cid = target['id'] if target else case_id
    else:
        target = next((r for r in results if r.get('status') != 'PASS'), results[0] if results else None)
        cid = target['id'] if target else None
    if not cid:
        raise ValueError('No case found in report')
    events = [e for e in (traces or []) if e and e.get('id') == cid]
    if not events:
        raise ValueError(f'No events for case {cid}')
    t0 = next((e['tick'] for e in events if e.get('kind') == 'received' and isinstance(e.get('tick'), int)),
              next((e['tick'] for e in events if e.get('kind') == 'before' and isinstance(e.get('tick'), int)),
                   events[0].get('tick', 0)))
    max_age = max((e['tick'] - t0 for e in events if isinstance(e.get('tick'), int)), default=0)
    slot_to_type = _build_slot_type_map(events)
    npc_names, proj_names, buff_names = _build_entity_names(events)

    if window:
        start_age, end_age = _parse_window_spec(window)
        mode_label = f'window {start_age}..{end_age}t ({start_age / 60:.1f}..{end_age / 60:.1f}s)'
    elif around_injury is not None:
        hurts = [e for e in events if e.get('kind') == 'boss-hurt' or
                 (e.get('kind') == 'combat' and isinstance(e.get('data'), dict) and e['data'].get('kind') == 'hurt')]
        # Prefer boss-hurt when both exist so indices match brief.md Injuries numbering.
        boss_h = [e for e in hurts if e.get('kind') == 'boss-hurt']
        pool = boss_h or hurts
        if not pool:
            raise ValueError(f'No injury events found for {cid}')
        idx = int(around_injury)
        picked = pool[idx] if idx < 0 else pool[idx - 1] if 1 <= idx <= len(pool) else None
        if picked is None:
            raise ValueError(f'Injury index {idx} out of range (total {len(pool)})')
        center = picked['data'].get('age') if isinstance(picked.get('data'), dict) and isinstance(picked['data'].get('age'), int) else (picked['tick'] - t0)
        start_age, end_age = max(0, center - 180), center + 120
        mode_label = f'around injury #{around_injury} (@+{center}t / {center / 60:.1f}s)'
    else:
        tail_s = float(tail_seconds) if tail_seconds is not None else 10.0
        span = max(60, int(round(tail_s * 60.0)))
        start_age, end_age = max(0, max_age - span), max_age + 30
        mode_label = f'tail {tail_s:g}s ({start_age}..{max_age}t)'

    has_boss_state = any(e.get('kind') == 'boss-state' for e in events)
    allowed_kinds = {'boss-state', 'boss-hurt', 'sample', 'stage', 'reply', 'goal-change', 'survey', 'result'}
    if not has_boss_state:
        allowed_kinds.add('position')

    rows = []
    for e in events:
        if not isinstance(e.get('tick'), int):
            continue
        kind = e.get('kind')
        d = e.get('data')
        age = e['tick'] - t0
        if age < start_age or age > end_age:
            continue
        if kind == 'combat' and isinstance(d, dict) and d.get('kind') in ('hurt', 'death', 'respawn'):
            if has_boss_state and d.get('kind') == 'hurt':
                continue
            src = _proj_label(d.get('projectile'), d.get('projName'), proj_names) or _npc_label(
                d.get('npcType'), d.get('npc'), d.get('npcName'), slot_to_type, npc_names)
            extra = f' src={src}' if src else ''
            rows.append(f"+{age:5d}t ({age / 60:5.1f}s) combat:{d['kind']} dmg={d.get('damage')} life={d.get('life', d.get('lifeBefore'))}{extra}")
            continue
        if kind not in allowed_kinds:
            continue
        if kind == 'boss-state' and isinstance(d, dict):
            inp = (('L' if d.get('L') else '') + ('R' if d.get('R') else '') +
                   ('J' if d.get('J') else '') + ('D' if d.get('D') else '')) or '-'
            tx = f"{d['targetX']:.1f}" if isinstance(d.get('targetX'), (int, float)) else '?'
            ty = f"{d['targetY']:.1f}" if isinstance(d.get('targetY'), (int, float)) else '?'
            wing = f" w={d['wing']}" if d.get('wing') is not None else ''
            g = f" g={int(bool(d['ground']))}" if 'ground' in d else ''
            cd = f" cd={d['potionCd']}" if d.get('potionCd') is not None else ''
            fire = f" fire={int(bool(d['firing']))}" if 'firing' in d else ''
            cdead = ' ctrlDead' if d.get('ctrlDead') else ''
            db = ''
            if d.get('debuffs'):
                db_lbl = ','.join(filter(None, (_buff_label(b, buff_names) for b in d['debuffs'][:3])))
                if db_lbl:
                    db = f" db=[{db_lbl}]"
            ph = f" [{_normalize_phase(d['phase'])}{('/' + str(d['progress'])) if d.get('progress') is not None else ''}]" if d.get('phase') else ''
            rows.append(f"+{age:5d}t ({age / 60:5.1f}s) state  hp={d.get('hp')} e1={d.get('e1')} ai=({d.get('x')},{d.get('y')}) v=({d.get('vx')},{d.get('vy')}) boss=({tx},{ty}) r={d.get('range')} in={inp}{wing}{g}{cd}{fire}{cdead}{db}{ph}")
        elif kind == 'boss-hurt' and isinstance(d, dict):
            inp = (('L' if d.get('L') else '') + ('R' if d.get('R') else '') +
                   ('J' if d.get('J') else '') + ('D' if d.get('D') else '')) or '-'
            src = _proj_label(d.get('projectile'), d.get('projName'), proj_names) or _npc_label(
                d.get('npcType'), d.get('npc'), d.get('npcName'), slot_to_type, npc_names) or '?'
            tx = f" boss=({d['targetX']},{d['targetY']})" if d.get('targetX') is not None else ''
            cd = f" cd={d['potionCd']}" if d.get('potionCd') is not None else ''
            cdead = ' ctrlDead' if d.get('ctrlDead') else ''
            db = ''
            if d.get('debuffs'):
                db_lbl = ','.join(filter(None, (_buff_label(b, buff_names) for b in d['debuffs'][:3])))
                if db_lbl:
                    db = f" db=[{db_lbl}]"
            rows.append(f"+{age:5d}t ({age / 60:5.1f}s) HURT   -{d.get('damage')}hp (hp={d.get('life')}) src={src} ai=({d.get('x')},{d.get('y')}) v=({d.get('vx')},{d.get('vy')}){tx} r={d.get('range')} in={inp} w={d.get('wing')} dash={d.get('dashCd')}{cd}{cdead}{db} [{_normalize_phase(d.get('phase')) or '-'}]")
        elif kind == 'sample' and isinstance(d, dict):
            rows.append(f"+{age:5d}t ({age / 60:5.1f}s) sample pos=({d.get('tileX', 0):.1f},{d.get('tileY', 0):.1f}) hp={d.get('life')}/{d.get('max')} act={d.get('Activity')} mov={d.get('CompanionMovement')} blk={d.get('MovementBlockedReason')} goal={d.get('CurrentGoalId')}")
        elif kind == 'position' and isinstance(d, dict):
            x, y = d.get('x', 0), d.get('y', 0)
            rows.append(f"+{age:5d}t ({age / 60:5.1f}s) pos    ({x / 16:.1f},{y / 16:.1f}) hp={d.get('statLife')} dead={d.get('dead')}")
        elif kind == 'reply':
            rows.append(f"+{age:5d}t ({age / 60:5.1f}s) reply  {str(d).strip()[:140]}")
        elif kind == 'result' and isinstance(d, dict):
            rows.append(f"+{age:5d}t ({age / 60:5.1f}s) RESULT {d.get('status')} {(d.get('reason') or '')[:160]}")
        else:
            rows.append(f"+{age:5d}t ({age / 60:5.1f}s) {kind:6s} {json.dumps(d, ensure_ascii=False)[:140]}")

    header = [f"# Window {report.get('runId', '?')} / {cid} · {mode_label} · {len(rows)} events"]
    if len(rows) > limit:
        head = limit // 2
        tail = limit - head
        rows = rows[:head] + [f"... ({len(rows) - limit} middle rows omitted; narrow -Window to inspect all)"] + rows[-tail:]
    return '\n'.join(header + rows) + '\n'


def _load_run_bundle(folder):
    rep = json.loads((folder / 'report.json').read_text('utf-8-sig'))
    traces = []
    for line in trace_io.lines(folder / 'events.jsonl'):
        try:
            ev = json.loads(line)
            if isinstance(ev, dict) and 'id' in ev:
                traces.append(ev)
        except ValueError:
            pass
    return rep, traces


def render_history(base_dir, case_id=None, limit=10):
    """Scan recent completed runs and print a cross-run experiment ledger."""
    from pathlib import Path
    base = Path(base_dir)
    folders = sorted(
        (d for d in base.iterdir() if d.is_dir() and re.fullmatch(r'[0-9]{8}-[0-9]{6}-[a-f0-9]{8}', d.name) and (d / 'report.json').is_file()),
        key=lambda p: p.name, reverse=True
    )
    lines = [
        f"# History ({case_id or 'all cases'}, last {limit})",
        '',
        '|Run|Src|World|Case|Status|Reason|Dur|Primary%|DPS|Hurts(P/C)|LostHP|Potions|Top Hurt Sources|',
        '|---|---|---|---|---|---|---|---|---|---|---|---|---|'
    ]
    matched = 0
    for folder in folders:
        if matched >= limit:
            break
        try:
            rep = json.loads((folder / 'report.json').read_text('utf-8-sig'))
        except (OSError, ValueError):
            continue
        results = rep.get('results') or []
        rows = [r for r in results if not case_id or r['id'] == case_id or r.get('baseId') == case_id]
        if not rows:
            continue
        traces = None
        for r in rows:
            if matched >= limit:
                break
            m = r.get('metrics') or {}
            if traces is None:
                traces = []
                for line in trace_io.lines(folder / 'events.jsonl'):
                    try:
                        ev = json.loads(line)
                        if isinstance(ev, dict) and 'id' in ev:
                            traces.append(ev)
                    except ValueError:
                        pass
            ev = [e for e in traces if e['id'] == r['id']]
            if not m:
                m = _domain_metrics(r, ev) or {}
            ticks = m.get('elapsedTicks') or r.get('ticks')
            dur = f"{ticks / 60:.1f}s" if isinstance(ticks, (int, float)) and ticks > 0 else '-'
            ratio = m.get('primaryRatio')
            if ratio is None and m.get('initialLife') and m.get('bodyDmg') is not None:
                init_hp = m['initialLife'] - (m.get('starDamage') or 0)
                if init_hp > 0:
                    ratio = round(100.0 * (m['bodyDmg'] + (m.get('inferredDot') or 0)) / init_hp, 1)
            ratio_s = f"{ratio}%" if ratio is not None else '-'
            dps_s = str(m.get('bodyDps')) if m.get('bodyDps') is not None else '-'
            inj = m.get('injuries')
            proj_inj = m.get('projInjuries')
            if proj_inj is None and ev:
                proj_inj = sum(1 for e in ev if e.get('kind') == 'boss-hurt' and (e.get('data') or {}).get('projectile', 0) > 0)
            if inj is not None:
                hurts_s = f"{inj}({proj_inj}/{max(0, inj - proj_inj)})"
            else:
                hurts_s = '-'
            lost_s = str(m.get('lostLife')) if m.get('lostLife') is not None else '-'
            pot_s = str(m.get('potions')) if m.get('potions') is not None else '-'
            src_counts = hurt_source_counts(ev)
            top_src = ', '.join(f'{k}×{v}' for k, v in src_counts.most_common(3)) or '-'
            code = r.get('reasonCode') or reason_code(r, ev)
            src_hash = (rep.get('commonHash') or rep.get('sourceHash') or '?')[:8]
            world = (rep.get('world') or '?')[:22]
            lines.append(f"|{folder.name}|{src_hash}|{world}|{r['id']}|{r['status']}|{code}|{dur}|{ratio_s}|{dps_s}|{hurts_s}|{lost_s}|{pot_s}|{top_src}|")
            matched += 1
    if matched == 0:
        lines.append(f"|—|—|—|{case_id or '—'}|—|No matching completed runs|—|—|—|—|—|—|—|")
    return '\n'.join(lines) + '\n'


def render_compare(folder_a, folder_b, case_id=None):
    """Side-by-side comparison of two LiveTest runs including metric and hurt-source deltas."""
    rep_a, traces_a = _load_run_bundle(folder_a)
    rep_b, traces_b = _load_run_bundle(folder_b)
    by_a = {r['id']: r for r in rep_a.get('results') or []}
    by_b = {r['id']: r for r in rep_b.get('results') or []}
    common_ids = [cid for cid in by_b if cid in by_a and (not case_id or cid == case_id or by_b[cid].get('baseId') == case_id)]
    if not common_ids:
        raise ValueError(f'No matching cases between {folder_a.name} and {folder_b.name}')
    lines = [
        f"# Compare {folder_a.name} → {folder_b.name}",
        f"- Run A: `{folder_a.name}` · world={rep_a.get('world')} · src={(rep_a.get('sourceHash') or '?')[:12]} · common={(rep_a.get('commonHash') or '?')[:12]}",
        f"- Run B: `{folder_b.name}` · world={rep_b.get('world')} · src={(rep_b.get('sourceHash') or '?')[:12]} · common={(rep_b.get('commonHash') or '?')[:12]}",
    ]
    for cid in common_ids:
        ra, rb = by_a[cid], by_b[cid]
        eva = [e for e in traces_a if e['id'] == cid]
        evb = [e for e in traces_b if e['id'] == cid]
        ma = dict(ra.get('metrics') or _domain_metrics(ra, eva) or {})
        mb = dict(rb.get('metrics') or _domain_metrics(rb, evb) or {})
        for m in (ma, mb):
            if m.get('primaryRatio') is None and m.get('initialLife') and m.get('bodyDmg') is not None:
                init_hp = m['initialLife'] - (m.get('starDamage') or 0)
                if init_hp > 0:
                    m['primaryRatio'] = round(100.0 * (m['bodyDmg'] + (m.get('inferredDot') or 0)) / init_hp, 1)
        code_a = ra.get('reasonCode') or reason_code(ra, eva)
        code_b = rb.get('reasonCode') or reason_code(rb, evb)
        lines.append('')
        lines.append(f"## {cid}: {ra['status']} ({code_a}) → {rb['status']} ({code_b})")
        metric_rows = []
        for k in ('elapsedTicks', 'ticks', 'primaryRatio', 'bodyDps', 'firingPct', 'bodyDmg', 'handDmg',
                  'injuries', 'projInjuries', 'lostLife', 'potions', 'turns', 'zeroInputPct', 'meanRange',
                  'wave', 'score', 'hits', 'farthest', 'stalls'):
            va = ra.get('ticks') if k == 'ticks' else ma.get(k)
            vb = rb.get('ticks') if k == 'ticks' else mb.get(k)
            if isinstance(va, (int, float)) and isinstance(vb, (int, float)) and not isinstance(va, bool) and not isinstance(vb, bool):
                diff = round(vb - va, 2)
                sign = '+' if diff > 0 else ''
                metric_rows.append(f"|{k}|{va}|{vb}|{sign}{diff}|")
        if metric_rows:
            lines.extend(['', '|Metric|Run A|Run B|Delta|', '|---|---|---|---|', *metric_rows])
        sa, sb = hurt_source_counts(eva), hurt_source_counts(evb)
        if sa or sb:
            lines.extend(['', '|Hurt Source|Run A|Run B|Delta|', '|---|---|---|---|'])
            for src in sorted(sa.keys() | sb.keys(), key=lambda s: -(sb[s] + sa[s])):
                da, db = sa[src], sb[src]
                diff = db - da
                sign = '+' if diff > 0 else ''
                lines.append(f"|{src}|{da}|{db}|{sign}{diff}|")
    return '\n'.join(lines) + '\n'
