"""Offline evidence gate. Never infer success from the process exit code."""
import json
import math
import os
from collections import Counter

from analysis_report import interaction_metrics


def atomic(path, text):
    tmp = path.with_suffix(path.suffix+'.tmp')
    tmp.write_text(text, 'utf8')
    os.replace(tmp, path)


def records(file):
    if not file.exists():
        return []
    rows = []
    for line in file.read_text('utf8', errors='replace').splitlines():
        try:
            event = json.loads(line)
            if isinstance(event, dict) and all(k in event for k in ('id','data','kind','tick','time')):
                rows.append(event)
                continue
        except ValueError:
            pass
        rows.append(None)
    return rows


def count(s, item):
    return sum(i['stack'] for i in s['bag'] if i['type']==item)


def _base_id(r):
    return r.get('baseId') or r['id']


def defect(r, trace, client):
    """Return a reason to quarantine a proposed PASS, including corrupt evidence."""
    by = lambda kind: [e for e in trace if e['kind']==kind]
    if len(by('before'))!=1 or len(by('result'))!=1:
        return 'missing or repeated boundary'
    end = by('result')[0]['data']
    a, b = by('before')[0]['data'], r['after']
    if not b or end['status']!='PASS' or b!=end['after']:
        return 'terminal evidence mismatch'
    packets = [e['data'] for e in by('received')]
    if not packets or len(set(p['sequence'] for p in packets))!=len(packets):
        return 'missing or duplicate sequence'
    sent = [e['data'] for e in client if e['kind']=='sent']
    if not all(any(all(p[k]==s[k] for k in ('sequence','text','automatic')) for s in sent) for p in packets):
        return 'unmatched client packet'
    if not any(e['kind']=='dispatch' and e['data']['entry']==r['entry'] for e in client):
        return 'missing client entry'
    if r['inputTick']!=by('received')[0]['tick'] or by('before')[0]['tick']>r['inputTick']:
        return 'wrong request tick'
    receipt = r.get('receipt')
    if receipt and receipt['acceptedTick']<r['inputTick']:
        return 'stale receipt'
    case=_base_id(r)
    if case in ('life','life-id','life-msg','restore','disk-reload'):
        if count(a,29)!=1 or count(b,29)!=0 or b['max']-a['max']!=20:
            return 'growth without consumption'
    if case in ('flat','walk-speed','mount-slime-movement','private','mention','step'):
        if b['x']-a['x']<320 or r['moving']<60:
            return 'missing travel'
    if case in ('melee','ranged'):
        hits = [e['data'] for e in by('combat') if e['data'].get('kind') in ('item-hit','projectile-hit')]
        if not hits or b['damage']<=0 or not any(h['damage']>0 and h['targetLifeAfter']<a['enemyLife'] for h in hits):
            return 'missing attributed damage'
    if case=='cancel' and (abs(b['vx'])>.1 or b['StopRevision']<=a['StopRevision'] or b['CurrentGoalId']):
        return 'continued after cancellation'
    if case in ('crate','shop','house','wire','scoop','take','take-msg','fish-catch','night-eye','goblins'):
        if b['CurrentGoalId'] or not receipt or receipt['status']!='succeeded':
            return 'work not finished'
    return None


def mirror_defect(r,trace,client):
    start=next(e['time'] for e in trace if e['kind']=='received')
    end=next(e['time'] for e in trace if e['kind']=='result')
    frames=[e['data'] for e in client if e['kind']=='mirror' and start<=e['time']<=end and e['data'].get('exists')]
    if len(frames)<2:
        return 'INCONCLUSIVE','Too few mirror samples'
    a=r['after']
    case=_base_id(r)
    def match(f):
        if f['name']!=a['name'] or f['hair']!=a['hair']:
            return False
        if case=='sync-role':
            return f['role']=='combat'
        if case=='sync-hook':
            return f['gear'][4]==a['gear'][4] and f['gear'][4]!=0
        if case=='sync-life':
            return f['max']==a['max'] and f['life']==a['life']
        if case=='sync-mount':
            return f['mounted'] and f['mount']==a['mount']
        if case=='sync-teleport':
            return abs(f['x']-a['x'])<16 and abs(f['y']-a['y'])<16
        if case=='sync-death':
            return not f['dead'] and f['life']>0
        return False
    if case=='sync-role':
        changes=[f for f in frames if f['name']=='松果验证员' and f['role']=='logistics' and f['hairRgb']=='#336699']
        if len(changes)<2:
            return 'INCONCLUSIVE','No sustained client name, color and role update'
        if not any(e['kind']=='chat-input' and e['data']['raw'].startswith('@松果验证员') for e in client):
            return 'ERROR','No named chat dispatch'
    if case=='sync-death':
        death=next((i for i,f in enumerate(frames) if f['dead']),None)
        if death is None:
            return 'INCONCLUSIVE','No client death sample'
        frames=frames[death+1:]
    if len(frames)<2:
        return 'INCONCLUSIVE','Insufficient samples after transition'
    if not all(match(f) for f in frames[-2:]):
        return 'FAIL','Last two client mirror samples disagree with authoritative outcome'
    return None


def delivery_defect(trace, client):
    end=next(e['time'] for e in trace if e['kind']=='result')
    starts=[e for e in client if e['kind']=='inventory-before']
    if len(starts)!=1:
        return 'INCONCLUSIVE','Missing unique client inventory baseline'
    start=starts[0]
    frames=[e for e in client if e['kind']=='inventory' and start['time']<e['time']<=end]
    if len({e['tick'] for e in frames[-2:]})<2:
        return 'INCONCLUSIVE','Missing client inventory samples'
    for e in frames[-2:]:
        if any(e['data'][key]-start['data'][key]!=n for key,n in [('bows',1),('arrows',50)]):
            return 'FAIL','Client inventory disagrees with server delivery'
    return None


def _bag_map(s):
    totals = Counter()
    for item in (s or {}).get('bag') or []:
        totals[item['type']] += item['stack']
    return totals


def _auto_attributed_hit(case_id, suite):
    if case_id in ('melee', 'ranged', 'melee-step', 'ranged-retreat', 'ranged-chase', 'ranged-cover',
                   'single-hit', 'throw-star', 'guard-night', 'guard-pumpkin',
                   'minion', 'sentry', 'whip', 'yoyo', 'flail', 'missile', 'charge', 'channel'):
        return True
    return case_id.startswith('boss-')


_FULL_KILL_BOSSES = {
    'boss-king-slime', 'boss-eye-long', 'boss-eow', 'boss-boc', 'boss-bee', 'boss-skull-long', 'boss-wof',
    'boss-prime-long', 'boss-twins-dual', 'boss-destroyer', 'boss-plantera'
}


def contract_defect(r, trace, client, visitor=None):
    by = lambda kind: [e for e in trace if e['kind'] == kind]
    before = by('before')[0]['data']
    after = r['after']
    case = _base_id(r)
    contract = dict(r.get('contract') or {})
    if _auto_attributed_hit(case, r.get('suite')) and 'requireAttributedHit' not in contract:
        contract['requireAttributedHit'] = True
    if contract.get('requireAttributedHit'):
        hits = [e['data'] for e in by('combat') if e['data'].get('kind') in ('item-hit', 'projectile-hit') and e['data'].get('damage', 0) > 0]
        if not hits:
            return 'ERROR', 'evidence', 'missing attributed combat hit'
    min_ratio = contract.get('minPrimaryDamageRatio')
    if min_ratio is None and case in _FULL_KILL_BOSSES:
        min_ratio = 0.90
    if min_ratio is not None:
        boss_m = next((e['data'] for e in reversed(by('boss-metrics')) if isinstance(e.get('data'), dict)), None)
        if boss_m and isinstance(boss_m.get('initialLife'), int) and boss_m['initialLife'] > 0:
            max_hp = boss_m['initialLife']
            ai_dmg = boss_m.get('bodyDamage', 0)
            env_dmg = boss_m.get('envDamage', 0)
            if ai_dmg < int(max_hp * min_ratio) or ai_dmg + env_dmg < max_hp:
                return 'FAIL', 'evidence', f'insufficient primary AI boss damage ({ai_dmg}+{env_dmg}env / {max_hp}, minRatio={min_ratio})'
            max_hp2 = boss_m.get('secondInitialLife') or 0
            if isinstance(max_hp2, int) and max_hp2 > 0:
                ai_dmg2 = boss_m.get('secondDamage', 0)
                env_dmg2 = boss_m.get('secondEnvDamage', 0)
                if ai_dmg2 < int(max_hp2 * min_ratio) or ai_dmg2 + env_dmg2 < max_hp2:
                    return 'FAIL', 'evidence', f'insufficient secondary AI boss damage ({ai_dmg2}+{env_dmg2}env / {max_hp2}, minRatio={min_ratio})'
    if 'requireReceipt' in contract:
        allowed = contract['requireReceipt']
        allowed = [allowed] if isinstance(allowed, str) else list(allowed)
        receipt = r.get('receipt')
        if not receipt or receipt.get('acceptedTick', -1) < r['inputTick'] or receipt.get('status') not in allowed:
            return 'ERROR', 'evidence', 'missing or mismatched work receipt'
        if not contract.get('allowActiveGoal') and after.get('CurrentGoalId'):
            return 'ERROR', 'evidence', 'goal still active after terminal receipt'
    if contract.get('requireCleanStop'):
        if abs(after.get('vx', 0)) > .1 or after.get('StopRevision', 0) <= before.get('StopRevision', 0) or after.get('CurrentGoalId'):
            return 'ERROR', 'evidence', 'incomplete stop state'
    if 'minTravelPx' in contract:
        dx = after.get('x', 0) - before.get('x', 0)
        dy = after.get('y', 0) - before.get('y', 0)
        if math.hypot(dx, dy) < contract['minTravelPx']:
            return 'ERROR', 'evidence', 'insufficient travel distance'
    if 'consumeItem' in contract:
        spec = contract['consumeItem']
        delta = count(before, spec['type']) - count(after, spec['type'])
        if 'exact' in spec and delta != spec['exact'] or 'minDelta' in spec and delta < spec['minDelta']:
            return 'ERROR', 'evidence', f"item #{spec['type']} consumption mismatch (delta={delta})"
    if 'gainItem' in contract:
        spec = contract['gainItem']
        delta = count(after, spec['type']) - count(before, spec['type'])
        if 'exact' in spec and delta != spec['exact'] or 'minDelta' in spec and delta < spec['minDelta']:
            return 'ERROR', 'evidence', f"item #{spec['type']} gain mismatch (delta={delta})"
    if contract.get('preserveBag') and _bag_map(before) != _bag_map(after):
        return 'ERROR', 'evidence', 'bag changed on read-only or refused operation'
    if contract.get('requireVisitorMirror'):
        v = visitor or []
        start = next(e['time'] for e in trace if e['kind'] == 'received')
        end = next(e['time'] for e in trace if e['kind'] == 'result')
        frames = [e['data'] for e in v if e['kind'] == 'mirror' and start <= e['time'] <= end and e['data'].get('exists')]
        if len(frames) < 2:
            return 'INCONCLUSIVE', 'client-sync', 'Too few visitor mirror samples'
        if not all(f.get('canControl') is False and f.get('name') == after.get('name') and f.get('hair') == after.get('hair') and
                   f.get('mounted') == after.get('mounted') and f.get('mount') == after.get('mount') and
                   (f.get('gear') or [0]*5)[4] == (after.get('gear') or [0]*5)[4] for f in frames[-2:]):
            return 'FAIL', 'client-sync', 'Visitor mirror disagrees with authoritative state'
    if contract.get('requireVisitorPrivateSilence'):
        v = visitor or []
        start = next(e['time'] for e in trace if e['kind'] == 'received')
        end = next(e['time'] for e in trace if e['kind'] == 'result')
        primary_replies = [e['data'].get('text', '') for e in client if e['kind'] == 'client-reply' and start <= e['time'] <= end]
        visitor_replies = [e['data'].get('text', '') for e in v if e['kind'] == 'client-reply' and start <= e['time'] <= end]
        if not any('功能装备' in t for t in primary_replies):
            return 'INCONCLUSIVE', 'client-sync', 'Controller client did not observe private reply'
        if visitor_replies:
            return 'FAIL', 'client-sync', 'Visitor client leaked private reply'
    if contract.get('requireVisitorDenied'):
        v = visitor or []
        req_probes = 3 if contract['requireVisitorDenied'] is True else int(contract['requireVisitorDenied'])
        start = next(e['time'] for e in trace if e['kind'] == 'received')
        end = next(e['time'] for e in trace if e['kind'] == 'result')
        dispatches = [e['data'] for e in v if e['kind'] == 'dispatch' and start <= e['time'] <= end]
        vreplies = [e['data'].get('text', '') for e in v if e['kind'] == 'client-reply' and start <= e['time'] <= end]
        if len(dispatches) < req_probes:
            return 'INCONCLUSIVE', 'client-sync', f'Visitor dispatched {len(dispatches)}/{req_probes} expected probe commands'
        if not any('只有当前控制者' in t for t in vreplies):
            return 'FAIL', 'client-sync', 'Visitor did not receive controller-only denial'
    return None


def validate(r, trace, client, visitor=None):
    if r['status']!='PASS':
        return
    try:
        problem=defect(r,trace,client)
        if not problem:
            contract_fail = contract_defect(r, trace, client, visitor)
            if contract_fail:
                r.update(status=contract_fail[0], phase=contract_fail[1], reason=contract_fail[2])
                return
        if not problem and 'expectedInteraction' in r:
            expected = r['expectedInteraction']
            keys = {'messages', 'clarifications', 'proposals', 'confirmations'}
            if not isinstance(expected, dict) or set(expected) != keys or any(
                    type(v) is not int or v < 0 for v in expected.values()):
                raise ValueError('invalid interaction expectations')
            actual = interaction_metrics(r, trace, client)
            differences = [f'{k}: expected {v}, observed {actual[k]}' for k, v in expected.items()
                           if actual[k] != v]
            if differences:
                r.update(status='FAIL', phase='interaction', reason=', '.join(differences))
                return
        case = _base_id(r)
        if not problem and (r.get('suite')=='sync' or case=='handoff-msg'):
            sync=delivery_defect(trace,client) if case=='handoff-msg' else mirror_defect(r,trace,client)
            if sync:
                r.update(status=sync[0],phase='client-sync',reason=sync[1])
                return
    except (KeyError,TypeError,ValueError,IndexError,AttributeError):
        problem='invalid evidence schema'
    if problem:
        r.update(status='ERROR', phase='evidence', reason=problem)
