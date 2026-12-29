"""Read-only interpretation of LiveTest evidence. Verdicts belong to the runner."""
import json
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
    if path.is_file():
        with path.open(encoding='utf-8-sig', errors='replace') as stream:
            for line in stream:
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
        return dict(kind='boss', hits=boss.get('bossHits'), bodyDmg=boss.get('bodyDamage'),
                    handDmg=boss.get('handDamage'), injuries=boss.get('injuries'),
                    lostLife=boss.get('lostLife'), closeTicks=boss.get('closeTicks'),
                    meanRange=round(boss['meanRange'], 1) if isinstance(boss.get('meanRange'), (int, float)) else None,
                    turns=boss.get('turns'), potions=boss.get('potions'))
    guard = next((e['data'] for e in reversed(events) if e.get('kind') == 'guard-metrics' and isinstance(e.get('data'), dict)), None)
    if guard:
        return dict(kind='guard', hits=guard.get('hitCount'), lastHit=guard.get('lastHit'),
                    damage=guard.get('damage'), life=guard.get('statLife'), potions=guard.get('potions'))
    survey_ev = next((e['data'] for e in reversed(events) if e.get('kind') == 'survey' and isinstance(e.get('data'), dict)), None)
    if survey_ev and isinstance(survey_ev.get('evidence'), dict):
        sv = survey_ev['evidence']
        return dict(kind='survey', ticks=case.get('ticks'), farthest=sv.get('farthest'),
                    scans=sv.get('scans'), spent=sv.get('spent'), received=sv.get('received'))
    if case.get('suite') in ('follow', 'movement', 'mobility'):
        m = _metrics(case)
        if any(m.get(k) is not None for k in ('firstNear', 'stalls', 'meanPxPerTick')):
            return dict(kind='motion', ticks=m.get('ticks'), firstNear=m.get('firstNear'),
                        stalls=m.get('stalls'), turns=m.get('turns'),
                        meanPx=round(m['meanPxPerTick'], 2) if isinstance(m.get('meanPxPerTick'), (int, float)) else None,
                        searches=m.get('searchCalls'))
    return None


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
    rows = []
    combat_inputs = 0
    combat_hits = 0
    combat_hurts = []
    first_hit = last_hit = None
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
    if combat_inputs or combat_hits or combat_hurts:
        combat_note = f"combat summary: inputs={combat_inputs}, hits={combat_hits}, hurts/deaths={len(combat_hurts)}"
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


def _log_tail_notes(folder, limit=8):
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
        for line in path.read_text('utf8', errors='replace').splitlines():
            if ('/ERROR]' in line or 'Exception:' in line) and 'Finding Mods' not in line:
                client_errs.append(f'{name}: {line.strip()[:160]}')
    if client_errs:
        notes.append(('client-errors', client_errs[-4:]))
    return notes


def render_brief(report, traces, client_rows=None, case_ids=None, folder=None):
    """Render an ultra-compact token-efficient summary & failure diagnosis."""
    by_case = defaultdict(list)
    for ev in traces or []:
        if ev and 'id' in ev:
            by_case[ev['id']].append(ev)
    results = report.get('results') or []
    wanted = set(case_ids) if case_ids else None
    scoped = [r for r in results if not wanted or r['id'] in wanted]
    for r in scoped:
        if 'metrics' not in r:
            m = _domain_metrics(r, by_case[r['id']])
            if m:
                r = dict(r, metrics=m)
    run_id = report.get('runId') or report.get('start', 'unknown')
    build_info = 'cached' if report.get('buildCached') else (f"{report['buildSeconds']}s" if report.get('buildSeconds') is not None else 'n/a')
    commit = (report.get('commit') or '')[:7]
    summary = report.get('summary') or {}
    summary_str = ', '.join(f'{k}={v}' for k, v in summary.items())
    lines = [
        f"# Brief {run_id} | {summary_str or 'empty'} | {report.get('seconds')}s (build {build_info}) | {commit}",
        f"World: {report.get('world')}/{report.get('player')} · transport={report.get('transport', 'off')} · truncated={bool(report.get('truncated'))}"
    ]
    if report.get('extraMods'):
        lines.append('ExtraMods: ' + ', '.join(f"{m['name']} {m['version']}{'(dep)' if m.get('autoDep') else ''}" for m in report['extraMods']))
    if wanted:
        missing = sorted(wanted - {r['id'] for r in scoped})
        if missing:
            lines.append(f"Not in run: {', '.join(missing)}")
    non_pass = [r for r in scoped if r.get('status') != 'PASS']
    if not non_pass and not wanted:
        lines.append(f"All {len(scoped)} cases passed. Full report: report.md")
        enriched_scoped = [dict(r, metrics=r.get('metrics') or _domain_metrics(r, by_case[r['id']])) for r in scoped]
        lines.extend(_metrics_table(enriched_scoped))
        return '\n'.join(lines) + '\n'

    targets = scoped if wanted else non_pass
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
        passed_n = sum(r.get('status') == 'PASS' for r in scoped)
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
        m = r.get('metrics') or _domain_metrics(r, ev)
        if m:
            m_parts = [f'{k}={v}' for k, v in m.items() if k != 'kind' and v is not None]
            lines.append(f"- Metrics ({m.get('kind')}): " + ', '.join(m_parts))
        rep_lines = _dedupe_replies(r.get('replies'))
        if rep_lines:
            lines.append('- Replies: ' + ' / '.join(rep_lines))
        timeline = _timeline_slice(ev)
        if timeline:
            lines.append('- Timeline:')
            lines.extend(f'  - {row}' for row in timeline)
        retry = {'model': '-Suite model -AllowOnline', 'protocol': '-Suite protocol', 'soak': '-Soak'}.get(r.get('suite'), '-Case ' + cid)
        lines.append(f"- Rerun: `./scripts/live-test.ps1 {retry}`")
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
    if folder and any(r.get('status') in ('TIMEOUT', 'BLOCKED', 'ERROR') for r in non_pass):
        for label, tail_lines in _log_tail_notes(folder):
            lines.append('')
            lines.append(f'### Log Tail ({label})')
            lines.extend(f'- {s}' for s in tail_lines)
    enriched_scoped = [dict(r, metrics=r.get('metrics') or _domain_metrics(r, by_case[r['id']])) for r in scoped]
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
                   sameSource=same_source, sameEnvironment=same_env)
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
    lines = ['', '## 领域矩阵', '', '用例数只表示本次选集。对照和新增按报告中的场景编号统计。', '',
             '|领域|对照|新增|本轮|' + '|'.join(STATUS) + '|', '|' + '---|' * (4 + len(STATUS))]
    for suite, row in sorted(matrix.items()):
        previous = f"{row['baseline']}|{row['added']}" if baseline else '—|—'
        lines.append(f"|{suite}|{previous}|{row['selected']}|" + '|'.join(str(row[s]) for s in STATUS) + '|')
    lines.extend(_metrics_table(results))
    if baseline:
        diff = report['comparison'] = _compare(report, baseline)
        lines += ['', '## 基线对照', '', f"对照运行 {diff['baseline']}。整轮耗时差 {diff.get('secondsDelta', '未知')} 秒。"
                  '差值按本轮减去对照轮计算。只有版本、源码、环境和用例条件相同时才列出通过项的度量差值，单轮差值不证明性能变化。']
        for key, label in [('regressions', '通过转失败'), ('recovered', '失败转通过'), ('persistent', '持续失败'),
                           ('reasonChanged', '失败阶段或原因变化'), ('unstableCandidates', '同条件波动待复查'),
                           ('added', '对照集中未出现'), ('removed', '从清单移除'), ('unselected', '本轮未选')]:
            lines.append(f"- {label} {len(diff[key])} 项 " + '、'.join(diff[key]))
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
              '真人保留项包括' + '、'.join(MANUAL) + '。', '', '## 场景明细', '']
    return lines
