"""Offline evidence gate. Never infer success from the process exit code."""
import json
import os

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
    case=r['id']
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
    def match(f):
        if f['name']!=a['name'] or f['hair']!=a['hair']:
            return False
        if r['id']=='sync-role':
            return f['role']=='combat'
        if r['id']=='sync-hook':
            return f['gear'][4]==a['gear'][4] and f['gear'][4]!=0
        if r['id']=='sync-life':
            return f['max']==a['max'] and f['life']==a['life']
        if r['id']=='sync-mount':
            return f['mounted'] and f['mount']==a['mount']
        if r['id']=='sync-teleport':
            return abs(f['x']-a['x'])<16 and abs(f['y']-a['y'])<16
        if r['id']=='sync-death':
            return not f['dead'] and f['life']>0
        return False
    if r['id']=='sync-role':
        changes=[f for f in frames if f['name']=='松果验证员' and f['role']=='logistics' and f['hairRgb']=='#336699']
        if len(changes)<2:
            return 'INCONCLUSIVE','No sustained client name, color and role update'
        if not any(e['kind']=='chat-input' and e['data']['raw'].startswith('@松果验证员') for e in client):
            return 'ERROR','No named chat dispatch'
    if r['id']=='sync-death':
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


def validate(r, trace, client):
    if r['status']!='PASS':
        return
    try:
        problem=defect(r,trace,client)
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
        if not problem and (r.get('suite')=='sync' or r['id']=='handoff-msg'):
            sync=delivery_defect(trace,client) if r['id']=='handoff-msg' else mirror_defect(r,trace,client)
            if sync:
                r.update(status=sync[0],phase='client-sync',reason=sync[1])
                return
    except (KeyError,TypeError,ValueError,IndexError,AttributeError):
        problem='invalid evidence schema'
    if problem:
        r.update(status='ERROR', phase='evidence', reason=problem)
