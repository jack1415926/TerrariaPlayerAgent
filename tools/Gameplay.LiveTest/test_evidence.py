"""Synthetic mutations of evidence only. These never count as product results."""
import tempfile
import unittest
from pathlib import Path
from types import SimpleNamespace

import evidence
import run


class EvidenceGate(unittest.TestCase):
    def setUp(self):
        self.after=dict(x=400, vx=0, StopRevision=2, CurrentGoalId=None, bag=[], max=120, damage=8)
        before=dict(x=0, enemyLife=25, StopRevision=1, bag=[dict(type=29,stack=1)], max=100)
        packet=dict(sequence=5, text='test',automatic=False)
        self.trace=[dict(kind='before',tick=1,data=before),
                    dict(kind='received',tick=3,data=packet),
                    dict(kind='result',tick=80,data=dict(status='PASS',after=self.after))]
        self.client=[dict(kind='dispatch',data=dict(entry='goal')),dict(kind='sent',data=packet)]
        self.case=dict(entry='goal',moving=70,inputTick=3,status='PASS',after=self.after)

    def verdict(self,case):
        result=dict(self.case,id=case)
        evidence.validate(result,self.trace,self.client)
        return result['status']

    def test_handoff_requires_stable_client_delta(self):
        self.trace[-1]['time']='05'
        self.client.append(dict(kind='inventory-before',time='01',data=dict(bows=2,arrows=3)))
        for tick in (2,3):
            self.client.append(dict(kind='inventory',tick=tick,time=f'0{tick}',data=dict(bows=3,arrows=53)))
        self.assertEqual(self.verdict('handoff-msg'),'PASS')
        for n in (3,103):
            self.client[-1]['data']['arrows']=n
            self.assertEqual(self.verdict('handoff-msg'),'FAIL')
        self.client.pop()
        self.assertEqual(self.verdict('handoff-msg'),'INCONCLUSIVE')

    def test_interaction_counts_require_explicit_consent_only_when_expected(self):
        self.case['expectedInteraction'] = dict(messages=1, clarifications=0, proposals=0, confirmations=0)
        self.assertEqual(self.verdict('ordinary'), 'PASS')
        self.trace.insert(-1, dict(kind='reply', tick=5, data='[TPA] 提议：整理仓库。'))
        packet = dict(sequence=6, text='确认', automatic=True)
        self.trace.insert(-1, dict(kind='received', tick=6, data=packet))
        self.client.append(dict(kind='sent', data=packet))
        self.assertEqual(self.verdict('ordinary'), 'FAIL')
        self.case['expectedInteraction'].update(messages=2, proposals=1, confirmations=1)
        self.assertEqual(self.verdict('sensitive'), 'PASS')
        self.trace.insert(-1, dict(kind='stage', tick=7, data=dict(intent='clarification')))
        self.assertEqual(self.verdict('sensitive'), 'FAIL')
        self.case['expectedInteraction'] = dict(messages=2)
        self.assertEqual(self.verdict('malformed'), 'ERROR')

    def test_no_travel(self):
        self.assertEqual(self.verdict('flat'),'PASS')
        self.after['x']=1
        self.assertEqual(self.verdict('flat'),'ERROR')

    def test_damage_without_hit(self):
        self.assertEqual(self.verdict('ranged'),'ERROR')

    def test_unconsumed(self):
        self.assertEqual(self.verdict('life-id'),'PASS')
        self.after['bag']=[dict(type=29,stack=1)]
        self.assertEqual(self.verdict('life-id'),'ERROR')

    def test_duplicate_or_missing(self):
        self.trace.append(self.trace[-1])
        self.assertEqual(self.verdict('flat'),'ERROR')
        self.trace.pop()
        self.client.pop()
        self.assertEqual(self.verdict('flat'),'ERROR')

    def test_stale_and_waiting(self):
        self.case['receipt']=dict(acceptedTick=2,status='succeeded')
        self.assertEqual(self.verdict('take'),'ERROR')
        self.case['receipt']['acceptedTick']=3
        self.assertEqual(self.verdict('take'),'PASS')
        self.after['CurrentGoalId']='waiting'
        self.assertEqual(self.verdict('take'),'ERROR')

    def test_stop_drift(self):
        self.after['vx']=1
        self.assertEqual(self.verdict('cancel'),'ERROR')

    def test_truncated_tail(self):
        with tempfile.TemporaryDirectory() as tmp:
            path=Path(tmp)/'e.jsonl'
            evidence.atomic(path,'{"time":"x","id":"a","kind":"before","tick":1,"data":{}}\n{')
            self.assertEqual([e and e['kind'] for e in evidence.records(path)],['before',None])

    def test_mirror_requires_two_independent_samples(self):
        self.after.update(name='测试',hair=3,max=120,life=120)
        row=dict(id='sync-life',after=self.after)
        trace=[dict(kind='received',time='01'),dict(kind='result',time='09')]
        mirror=dict(exists=True,name='测试',hair=3,max=120,life=120)
        client=[dict(kind='mirror',time='02',data=mirror)]
        self.assertEqual(evidence.mirror_defect(row,trace,client)[0],'INCONCLUSIVE')
        client.append(dict(kind='mirror',time='03',data=dict(mirror,max=100)))
        self.assertEqual(evidence.mirror_defect(row,trace,client)[0],'FAIL')
        client[1]['data']['max']=120
        self.assertIsNone(evidence.mirror_defect(row,trace,client))

    def test_recovery_excludes_unstarted_cases(self):
        from contextlib import redirect_stdout
        from io import StringIO
        with tempfile.TemporaryDirectory() as tmp:
            folder=Path(tmp)
            report=dict(start='test',online=False,world='copy',player='p',commit='test')
            cases=[dict(id=n,suite='control',command='test',expect='stop',entry='goal') for n in ('a','b','c')]
            evidence.atomic(folder/'a.json','{')
            with redirect_stdout(StringIO()):
                result=run.publish(folder,report,cases,None,True)
            self.assertEqual(result,2)
            self.assertFalse((folder/'report.json').exists())
            self.assertEqual([r['status'] for r in report['results']],['ERROR','SKIP','SKIP'])

    def test_duplicate_selected_before_any_launch(self):
        rows=run.catalog_rows()
        self.assertEqual(len(rows),len(set(c['id'] for c in rows)))
        self.assertTrue(all(c['limit']>0 for c in rows))

    def test_declarative_contract_gates(self):
        # preserveBag fails if bag changed
        case = dict(self.case, id='custom-readonly', contract=dict(preserveBag=True))
        evidence.validate(case, self.trace, self.client)
        self.assertEqual(case['status'], 'ERROR')
        # consumeItem / gainItem check
        self.after['bag'] = [dict(type=40, stack=100)]
        case2 = dict(self.case, id='custom-craft', contract=dict(consumeItem=dict(type=29, exact=1), gainItem=dict(type=40, exact=100)))
        evidence.validate(case2, self.trace, self.client)
        self.assertEqual(case2['status'], 'PASS')
        case3 = dict(self.case, id='custom-craft-bad', contract=dict(gainItem=dict(type=40, exact=50)))
        evidence.validate(case3, self.trace, self.client)
        self.assertEqual(case3['status'], 'ERROR')
        # Auto attributed hit gate catches boss-* without combat hit event
        boss_case = dict(self.case, id='boss-eye')
        evidence.validate(boss_case, self.trace, self.client)
        self.assertEqual(boss_case['status'], 'ERROR')
        self.trace.insert(-1, dict(kind='combat', tick=20, data=dict(kind='projectile-hit', damage=25)))
        boss_ok = dict(self.case, id='boss-eye')
        evidence.validate(boss_ok, self.trace, self.client)
        self.assertEqual(boss_ok['status'], 'PASS')

    def test_mp2_visitor_evidence_gates(self):
        self.trace[1]['time'] = '01'
        self.trace[-1]['time'] = '09'
        self.after.update(name='AI', hair=1, mounted=True, mount=3, gear=[0, 0, 0, 0, 84])
        # Visitor mirror must exist, have canControl=False, and match authoritative state across >=2 samples
        mirror = dict(exists=True, canControl=False, name='AI', hair=1, mounted=True, mount=3, gear=[0, 0, 0, 0, 84])
        visitor = [dict(kind='mirror', time='02', data=mirror), dict(kind='mirror', time='04', data=mirror)]
        c_mirror = dict(self.case, id='mp2-late-join', contract=dict(requireVisitorMirror=True))
        evidence.validate(c_mirror, self.trace, self.client, visitor=visitor)
        self.assertEqual(c_mirror['status'], 'PASS')
        visitor[1]['data'] = dict(mirror, canControl=True)
        c_mirror_bad = dict(self.case, id='mp2-late-join', contract=dict(requireVisitorMirror=True))
        evidence.validate(c_mirror_bad, self.trace, self.client, visitor=visitor)
        self.assertEqual(c_mirror_bad['status'], 'FAIL')
        # Private reply isolation fails if visitor sees any client-reply
        self.client.append(dict(kind='client-reply', time='03', data=dict(text='[TPA] 功能装备：无')))
        c_priv = dict(self.case, id='mp2-private-isolation', contract=dict(requireVisitorPrivateSilence=True))
        evidence.validate(c_priv, self.trace, self.client, visitor=[])
        self.assertEqual(c_priv['status'], 'PASS')
        c_priv_leak = dict(self.case, id='mp2-private-isolation', contract=dict(requireVisitorPrivateSilence=True))
        evidence.validate(c_priv_leak, self.trace, self.client,
                          visitor=[dict(kind='client-reply', time='03', data=dict(text='leaked'))])
        self.assertEqual(c_priv_leak['status'], 'FAIL')

    def test_boss_env_damage_and_repeat_base_id_gate(self):
        self.trace.insert(-1, dict(kind='combat', tick=20, data=dict(kind='projectile-hit', damage=250)))
        # Legit 97.5% AI kill + 2,013 Falling Star envDamage passes under repeat ID
        self.trace.insert(-1, dict(kind='boss-metrics', tick=75, data=dict(
            initialLife=80000, bodyDamage=78000, envDamage=2013)))
        ok_case = dict(self.case, id='boss-destroyer__r2', baseId='boss-destroyer', repeatIndex=2, repeatTotal=3)
        evidence.validate(ok_case, self.trace, self.client)
        self.assertEqual(ok_case['status'], 'PASS')
        # Excessive env damage (AI < 90%) fails
        self.trace[-2]['data'] = dict(initialLife=80000, bodyDamage=60000, envDamage=20000)
        low_ai = dict(self.case, id='boss-destroyer__r2', baseId='boss-destroyer')
        evidence.validate(low_ai, self.trace, self.client)
        self.assertEqual(low_ai['status'], 'FAIL')
        # Zero env damage but short AI damage fails
        self.trace[-2]['data'] = dict(initialLife=80000, bodyDamage=79000, envDamage=0)
        short_ai = dict(self.case, id='boss-destroyer')
        evidence.validate(short_ai, self.trace, self.client)
        self.assertEqual(short_ai['status'], 'FAIL')
