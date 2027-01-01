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
        self.assertEqual({c['id'] for c in rows if c['limit'] == 0}, evidence.FULL_KILL_BOSSES)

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
        boss_case = dict(self.case, id='boss-skull')
        evidence.validate(boss_case, self.trace, self.client)
        self.assertEqual(boss_case['status'], 'ERROR')
        self.trace.insert(-1, dict(kind='combat', tick=20, data=dict(kind='projectile-hit', damage=25)))
        boss_ok = dict(self.case, id='boss-skull')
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

    def kill_case(self, **changes):
        self.client[-1]['data']['dispatchSerial'] = 2
        self.trace.insert(1, dict(kind='send', tick=2, data=dict(entry='goal', command='test', serial=2)))
        self.trace.insert(3, dict(kind='accepted', tick=3, data=True))
        self.after.update(CurrentGoalId='original', life=100)
        self.case.update(id='boss-destroyer__r2', baseId='boss-destroyer',
                         contract=dict(evidence.KILL_DEFAULTS), accepted=True, boundGoal='original')
        metrics = dict(terminal='native-kill', remaining=0, killedPrimary=True, originalGoal='original', finalGoal='original',
                       initialLife=80000, bodyDamage=78000, dotDamage=0, envDamage=2000, starDamage=0)
        metrics.update(changes)
        self.trace[:0] = [dict(kind='controller', tick=0, data=dict(actor=254)),
                          dict(kind='boss-start', tick=1, data=dict(slot=6, type=134, initialLife=metrics['initialLife']))]
        self.trace[-1:-1] = [
            dict(kind='goal-change', tick=4, data=dict(goal='original')),
            dict(kind='combat', tick=20, phase='execution',
                 data=dict(kind='projectile-hit', damage=metrics['bodyDamage'], attacker=254,
                           projectileOwner=254, npcType=135, npc=7)),
            dict(kind='boss-metrics', tick=75, data=metrics)]
        return metrics

    def test_boss_env_damage_and_repeat_base_id_gate(self):
        m = self.kill_case()
        self.assertEqual(self.verdict(self.case['id']), 'PASS')
        m.update(bodyDamage=60000, envDamage=20000)
        self.assertEqual(self.verdict(self.case['id']), 'FAIL')
        m.update(bodyDamage=79000, envDamage=0)
        self.assertEqual(self.verdict(self.case['id']), 'FAIL')
        m.update(bodyDamage=78000, envDamage=9601)
        self.assertEqual(self.verdict(self.case['id']), 'FAIL')
        m.update(envDamage=9600)
        self.assertEqual(self.verdict(self.case['id']), 'PASS')

    def test_boss_kill_requires_ledger_and_attributed_owner(self):
        m = self.kill_case()
        self.trace[-3]['data']['projectileOwner'] = 0
        self.assertEqual(self.verdict(self.case['id']), 'ERROR')
        self.trace[-3]['data']['projectileOwner'] = 254
        m['killedPrimary'] = False
        self.assertEqual(self.verdict(self.case['id']), 'ERROR')
        del self.trace[-2]
        self.assertEqual(self.verdict(self.case['id']), 'ERROR')

    def test_dot_star_and_twins(self):
        m = self.kill_case(initialLife=6265, bodyDamage=5314, dotDamage=947, envDamage=4)
        self.assertEqual(self.verdict(self.case['id']), 'ERROR')
        self.trace[-3]['data']['projectile'] = 172
        self.assertEqual(self.verdict(self.case['id']), 'PASS')
        m.update(dotDamage=0, starDamage=947)
        self.assertEqual(self.verdict(self.case['id']), 'ERROR')
        self.trace.insert(-2, dict(kind='falling-star', tick=40, data=dict(secondary=False, damage=947)))
        self.assertEqual(self.verdict(self.case['id']), 'PASS')
        m.update(starDamage=0)
        self.assertEqual(self.verdict(self.case['id']), 'FAIL')
        m.update(dotDamage=947, secondInitialLife=5000, secondDamage=4900, secondEnvDamage=100,
                 secondStarDamage=0, secondDotDamage=0, killedSecondary=True)
        rule = evidence.KILL_DEFAULTS
        self.assertIsNone(evidence.damage_defect('boss-twins-dual', m, rule))
        m.update(secondDamage=4300, secondEnvDamage=700)
        self.assertEqual(evidence.damage_defect('boss-twins-dual', m, rule)[0], 'FAIL')
        del m['secondInitialLife']
        self.assertEqual(evidence.damage_defect('boss-twins-dual', m, rule)[0], 'ERROR')

    def test_original_goal_cannot_disappear_then_resume(self):
        self.kill_case()
        self.trace[-2:-2] = [dict(kind='goal-change', tick=50, data=dict(goal=None)),
                             dict(kind='goal-change', tick=51, data=dict(goal='original'))]
        self.assertEqual(self.verdict(self.case['id']), 'FAIL')

    def test_only_one_matched_uninterrupted_dispatch_gets_execution_credit(self):
        self.kill_case()
        self.assertEqual(self.verdict(self.case['id']), 'PASS')
        self.assertTrue(evidence.interaction_metrics(self.case, self.trace, self.client)['assistance']['autonomousExecution'])
        self.client[-1]['data']['dispatchSerial'] = None
        self.assertEqual(self.verdict(self.case['id']), 'ERROR')
        a = evidence.interaction_metrics(self.case, self.trace, self.client)['assistance']
        self.assertEqual(a['outsideDispatch'], 1)
        self.assertFalse(a['autonomousExecution'])

    def test_wave_damage_cannot_replace_actual_second_wave(self):
        self.trace.insert(-1, dict(kind='combat', tick=12, data=dict(kind='projectile-hit', damage=10000)))
        moon = dict(age=7200, waveNumber=1, totalInvasionPoints=25, fieldHits=30, fieldDamage=10000)
        self.trace.insert(-1, dict(kind='field', tick=7200, data=moon))
        self.assertEqual(self.verdict('pumpkin-waves'), 'FAIL')
        moon['waveNumber'] = 2
        self.assertEqual(self.verdict('pumpkin-waves'), 'PASS')
        moon['age'] = 7199
        self.assertEqual(self.verdict('pumpkin-waves'), 'ERROR')

    def test_night_requires_zero_start_and_dawn_but_preserves_peak(self):
        self.case['contract'] = dict(observationTicks=32000, minWave=15, requireAttributedHit=True)
        start = dict(time=0, waveNumber=1, waveKills=0, totalInvasionPoints=0, snowMoon=True)
        end = dict(age=32390, waveNumber=0, totalInvasionPoints=0, peakWave=15, peakPoints=500,
                   dayTime=True, fieldHits=100)
        self.trace[-1:-1] = [dict(kind='wave-start', data=start, tick=1),
                             dict(kind='combat', tick=12, data=dict(kind='projectile-hit', damage=100)),
                             dict(kind='field', data=end, tick=32390)]
        self.assertEqual(self.verdict('frost-night'), 'PASS')
        end['peakWave'] = 14
        self.assertEqual(self.verdict('frost-night'), 'FAIL')
        end['peakWave'] = 15
        end['dayTime'] = False
        self.assertEqual(self.verdict('frost-night'), 'ERROR')
        end['dayTime'] = True
        start['waveNumber'] = 15
        self.assertEqual(self.verdict('frost-night'), 'ERROR')

    def test_night_needs_same_event_boss_spawn_but_not_wave_or_rare_drop(self):
        self.case['contract'] = dict(observationTicks=32000, minBossKills=1, requireAttributedHit=True)
        start = dict(time=0, waveNumber=1, waveKills=0, totalInvasionPoints=0, pumpkinMoon=True)
        end = dict(age=32390, dayTime=True, peakWave=4, peakPoints=100, bossKills=1)
        target = dict(spawn=1, type=325, whoAmI=12)
        kill = target.copy()
        self.trace[-1:-1] = [dict(kind='wave-start', data=start, tick=1),
                             dict(kind='combat', tick=12, data=dict(kind='projectile-hit', damage=100)),
                             dict(kind='moon-hit', tick=12, data=dict(target, dealt=100)),
                             dict(kind='moon-kill', tick=65, data=kill),
                             dict(kind='field', data=end, tick=32390)]
        self.assertEqual(self.verdict('pumpkin-night'), 'PASS')
        kill['spawn'] = 2
        self.assertEqual(self.verdict('pumpkin-night'), 'ERROR')
        end.update(peakWave=15, bossKills=0)
        self.assertEqual(self.verdict('pumpkin-night'), 'FAIL')
        kill.update(spawn=1, type=344)
        self.assertEqual(self.verdict('pumpkin-night'), 'FAIL')

    def test_event_recovery_requires_new_defense_input(self):
        def mark(tick, kind, **data):
            return dict(tick=tick, kind=kind, data=data)
        self.trace[-1:-1] = [
            dict(tick=4, kind='accepted', data=True), mark(5, 'owner-down'),
            mark(6, 'recovery-hit', dead=True, dealt=10, ActorGeneration=5),
            mark(10, 'owner-back', gap=700), mark(15, 'regrouped', gap=110),
            dict(tick=16, kind='combat', data=dict(kind='death')),
            dict(tick=20, kind='combat', data=dict(kind='respawn')),
            dict(tick=21, kind='combat', data=dict(kind='attack-input', source='defense', attackSequence=4)),
            dict(tick=25, kind='combat', data=dict(kind='projectile-hit', damage=9, attackSequence=4, npc=5)),
            mark(25, 'recovery-hit', dead=False, dealt=9, ActorGeneration=6, npc=5),
            mark(26, 'recovered')]
        self.assertEqual(self.verdict('event-recovery'), 'PASS')
        self.trace[-4]['tick'] = 15
        self.assertEqual(self.verdict('event-recovery'), 'ERROR')

    def test_assisted_recovery_is_not_autonomous(self):
        send = dict(kind='send', data=dict(entry='goal', command='support'))
        change = lambda value: dict(kind='support-change', data=dict(following=value))
        events = [dict(kind='send', data=dict(entry='action', command='stop')), self.trace[0],
                  send, self.trace[1], dict(kind='accepted', data=True), change(True), change(False),
                  dict(kind='fixture-action', data={}),
                  dict(kind='send', data=dict(send['data'], purpose='support-reissue')),
                  dict(kind='accepted', data=False), send, dict(kind='accepted', data=True),
                  change(True), change(False), change(True)]
        a = evidence.interaction_metrics(self.case, events, self.client)['assistance']
        self.assertEqual((a['initialInstructions'], a['reissues'], a['accepted'], a['rejected']), (1, 2, 2, 1))
        self.assertEqual((a['mode'], a['fixtureActions'], a['autoRecoveries'], a['assistedRecoveries']),
                         ('assisted', 1, 1, 1))
        self.assertFalse(a['autonomousExecution'])
