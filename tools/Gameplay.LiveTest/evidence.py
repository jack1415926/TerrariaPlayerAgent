"""Offline evidence gate. Never infer success from the process exit code."""
from collections import Counter
import json
import os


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


def validate(r, trace, client):
    if r['status']!='PASS':
        return
    try:
        problem=defect(r,trace,client)
    except (KeyError,TypeError,ValueError,IndexError,AttributeError):
        problem='invalid evidence schema'
    if problem:
        r.update(status='ERROR', phase='evidence', reason=problem)
