import json
import tempfile
import unittest
from datetime import datetime, timedelta, timezone
from pathlib import Path

from analysis_report import enrich, render_brief


def scenario(name, status='PASS', suite='control', **data):
    return dict(id=name, status=status, suite=suite, **data)


def report(*cases):
    return dict(results=list(cases), sourceHash='a', world='world', player='t', online=False, os='Windows',
                terraria='1.4.4.9', tml='tModLoader', client='Starting tModLoader client 1.4.4.9+2026.10.3.1')


def event(tick, kind, data=None):
    local = datetime(2026, 12, 24, 23, 59, 59, 980000) + timedelta(milliseconds=tick)
    return dict(id='test', time=local.astimezone(timezone.utc).isoformat(), tick=tick, kind=kind, data=data)


class AnalysisTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.folder = Path(tmp.name)

    def test_client_sequence_and_task_receipt(self):
        case = scenario('test', receipt=dict(id='task', acceptedTick=22, startedTick=24, elapsedTicks=6))
        client = [event(1, 'dispatch', dict(serial=1, entry='action')),
                  event(5, 'dispatch', dict(serial=2, entry='private')),
                  event(6, 'sent', dict(sequence=3)), event(12, 'sent', dict(sequence=4)),
                  event(17, 'mirror', dict(serverTick=12, exists=True, x=3, y=4)),
                  event(25, 'mirror', dict(serverTick=23, exists=True, x=100, y=200))]
        (self.folder / 'client-events.jsonl').write_text('\n'.join(map(json.dumps, client)) + '\n{', 'utf8')
        trace = [event(1, 'send', dict(entry='action', serial=1)), event(2, 'reply', 'reset'),
                 event(3, 'before', {}), event(4, 'send', dict(entry='private', serial=2)),
                 event(8, 'received', dict(text='拿木头', sequence=3)), event(9, 'reply', '提议：取木头'),
                 event(12, 'sample', dict(x=0, y=0)), event(15, 'received', dict(text='确认', sequence=4)),
                 event(22, 'stage', dict(goal='task')), event(24, 'stage', dict(controls=True, goal='task')),
                 event(30, 'result')]
        result = report(case)
        enrich(result, trace, self.folder)
        self.assertEqual(result['invalidClientEvents'], 1)
        self.assertEqual(case['mirror'], dict(samples=2, exists=2, sameTickPairs=1, maxOffsetPx=5.0))
        metrics = case['interaction']
        self.assertEqual(metrics['messages'], 2)
        self.assertEqual(metrics['confirmations'], 1)
        self.assertEqual(metrics['dispatches'], ['private'])
        self.assertEqual(metrics['clientToServerMs'], 2)
        self.assertEqual(metrics['serverDecisionMs'], 1)
        self.assertEqual(metrics['queuedToAcceptanceTicks'], 18)
        self.assertEqual(metrics['acceptanceToStartTicks'], 2)
        self.assertEqual(metrics['startToEndTicks'], 4)
        self.assertEqual(metrics['firstControlsTicks'], 16)
        self.assertIsNone(metrics['hostPendingMs'])

    def test_invalid_receipts_and_duplicated_prompt(self):
        trace = [event(1, 'before'), event(2, 'send', {}), event(4, 'received', dict(text='拿两个')),
                 event(4, 'stage', dict(intent='host')), event(5, 'host-result'), event(6, 'stage', dict(goal='current')),
                 event(6, 'reply', '[TPA] 什么物品？直接回复即可。'),
                 event(7, 'reply', '[TPA] 什么物品？直接回复即可。'), event(10, 'result')]
        for goal, tick in [('current', 2), ('old', 5)]:
            case = scenario('test', receipt=dict(id=goal, acceptedTick=tick, startedTick=7, elapsedTicks=3))
            enrich(report(case), trace, self.folder)
            metrics = case['interaction']
            self.assertEqual(metrics['hostPendingMs'], 1)
            self.assertEqual(metrics['clarifications'], 2)
            self.assertEqual(metrics['repeatedQuestions'], 1)
            self.assertIsNone(metrics['clientToServerMs'])
            self.assertIsNone(metrics['startToEndTicks'])

    def test_midnight_diagnostic_correlation_does_not_change_pass(self):
        result = report(scenario('test'))
        result['diagnostics'] = {'server': [dict(time=t, exception='NullReferenceException', frame='example')
                                             for t in ['23:59:59.995', '00:00:00.001', '00:00:00.050', None]]}
        trace = [event(5, 'before'), event(30, 'result')]
        enrich(result, trace, self.folder)
        group, = result['runtimeExceptions']
        self.assertEqual(group['count'], 4)
        self.assertEqual(group['cases'], {'test': 2})
        self.assertEqual(group['unassigned'], 2)
        self.assertEqual(result['coverage']['control']['PASS'], 1)
        self.assertFalse(result['issueGroups'])
        self.assertEqual(result['results'][0]['status'], 'PASS')

    def test_baseline_subset_and_outcome_transitions(self):
        old = report(scenario('a'), scenario('b', 'FAIL'), scenario('c', 'FAIL', reason='A'),
                     scenario('d'), scenario('e'), scenario('f'), scenario('g', ticks=123))
        new = report(scenario('a', 'FAIL', phase='offline-routing'), scenario('b'),
                     scenario('c', 'FAIL', phase='offline-routing', reason='B'), scenario('d', 'ERROR'),
                     scenario('g', ticks=111), scenario('h', 'SKIP'))
        new['catalogIds'] = list('abcdegh')
        original = json.dumps(old)
        lines = enrich(new, [], self.folder, old)
        self.assertEqual(json.dumps(old), original)
        diff = new['comparison']
        self.assertEqual(diff['regressions'], ['a'])
        self.assertEqual(diff['recovered'], ['b'])
        self.assertEqual(diff['persistent'], ['c'])
        self.assertEqual(diff['reasonChanged'], ['c'])
        self.assertEqual(diff['removed'], ['f'])
        self.assertEqual(diff['unselected'], ['e'])
        self.assertEqual(diff['unstableCandidates'], ['a', 'b'])
        self.assertEqual(diff['metricDelta']['g']['ticks'], -12)
        self.assertEqual(diff['added'], ['h'])
        self.assertEqual(new['issueGroups']['离线消息分发'], ['a', 'c'])
        self.assertIn('持续失败 1 项', '\n'.join(lines))
        new['client'] = 'Starting tModLoader client 1.4.4.9+other'
        enrich(new, [], self.folder, old)
        self.assertFalse(new['comparison']['metricDelta'])
        self.assertFalse(new['comparison']['unstableCandidates'])
        json.dumps(new)

    def test_render_brief_compacts_failures_collapses_blocked_and_extracts_metrics(self):
        boss_pass = scenario('boss-eye', 'PASS', entry='goal', phase='execution', ticks=620,
                             after=dict(life=355, max=400, tileX=100.0, tileY=50.0, Activity='战斗中'))
        fail_case = scenario('throw-star', 'TIMEOUT', entry='goal', phase='execution', ticks=425,
                             reason='Pending: throw-star: projectileHit=True, shuriken=8 (expected 9)',
                             pending='throw-star: projectileHit=True, shuriken=8 (expected 9)',
                             replies='[TPA] 命中\n[TPA] 命中\n[TPA] 命中',
                             before=dict(life=100, max=100, tileX=10.0, tileY=50.0, bag=[dict(type=42, stack=10)]),
                             after=dict(life=100, max=100, tileX=10.2, tileY=50.0, Activity='待命', bag=[dict(type=42, stack=8)]))
        blocked1 = scenario('b1', 'BLOCKED', entry='goal', phase='reset', ticks=180, reason='Stop not acknowledged')
        blocked2 = scenario('b2', 'BLOCKED', entry='goal', phase='reset', ticks=180, reason='Stop not acknowledged')
        rep = report(boss_pass, fail_case, blocked1, blocked2)
        rep.update(runId='20261229-110000-deadbeef', seconds=42.5, buildCached=True, buildSeconds=0.0,
                   commit='abcdef123456', summary=dict(PASS=1, TIMEOUT=1, BLOCKED=2))
        traces = [
            dict(id='boss-eye', tick=10, time='2026-12-29T00:00:01Z', kind='boss-metrics',
                 data=dict(bossHits=15, bodyDamage=500, handDamage=0, injuries=1, lostLife=20, closeTicks=10, meanRange=180.2, turns=2, potions=2)),
            dict(id='throw-star', tick=1, time='2026-12-29T00:00:02Z', kind='before', data=fail_case['before']),
            dict(id='throw-star', tick=5, time='2026-12-29T00:00:03Z', kind='position', data=dict(x=1, y=2)),
            dict(id='throw-star', tick=8, time='2026-12-29T00:00:04Z', kind='combat', data=dict(kind='attack-input')),
            dict(id='throw-star', tick=12, time='2026-12-29T00:00:05Z', kind='combat',
                 data=dict(kind='projectile-hit', damage=9, npcType=1, targetLifeAfter=16)),
            dict(id='throw-star', tick=426, time='2026-12-29T00:00:06Z', kind='result',
                 data=dict(status='TIMEOUT', reason=fail_case['reason'])),
        ]
        brief = render_brief(rep, traces)
        self.assertIn('build cached', brief)
        self.assertIn('### TIMEOUT throw-star', brief)
        self.assertIn('#42:10→8', brief)
        self.assertIn('[TPA] 命中 (×3)', brief)
        self.assertIn('combat summary: inputs=1, hits=1', brief)
        self.assertNotIn('position:', brief)
        self.assertIn('Collapsed 1 identical BLOCKED: b2', brief)
        self.assertIn('## 关键指标', brief)
        self.assertIn('boss-eye', brief)
        # Explicit case_ids filter isolates a single case cleanly.
        single = render_brief(rep, traces, case_ids=['throw-star'])
        self.assertIn('throw-star', single)
        self.assertNotIn('Collapsed', single)
        # Server log tail filters progress noise and surfaces kicks/errors on TIMEOUT/BLOCKED/ERROR.
        (self.folder / 'server.log').write_text('正在加载世界数据： 50%\n服务器已启动\n127.0.0.1已踢出：已在此服务器上。\n', 'utf8')
        (self.folder / 'client2.log').write_text('[14:00:00] [Main Thread/DEBUG] [tML]: Skipped Mod\n[14:00:01] [Main Thread/ERROR] [tML]: Connect failed\n', 'utf8')
        with_logs = render_brief(rep, traces, folder=self.folder)
        self.assertIn('### Log Tail (server.log)', with_logs)
        self.assertIn('已踢出：已在此服务器上', with_logs)
        self.assertNotIn('正在加载世界数据', with_logs)
        self.assertIn('Connect failed', with_logs)
        self.assertNotIn('Skipped Mod', with_logs)

    def test_tactical_views_repeat_summary_baseline_delta_and_timings(self):
        r1 = scenario('boss-prime-long__r1', 'PASS', baseId='boss-prime-long', repeatIndex=1, repeatTotal=3,
                      suite='combat', entry='goal', phase='execution', ticks=4400)
        r2 = scenario('boss-prime-long__r2', 'PASS', baseId='boss-prime-long', repeatIndex=2, repeatTotal=3,
                      suite='combat', entry='goal', phase='execution', ticks=4600)
        r3 = scenario('boss-prime-long__r3', 'FAIL', baseId='boss-prime-long', repeatIndex=3, repeatTotal=3,
                      suite='combat', entry='goal', phase='execution', ticks=2800, reason='dead')
        traces = [
            dict(id='boss-prime-long__r1', tick=10, time='2026-12-30T00:00:01Z', kind='before', data=dict(life=400, max=400)),
            dict(id='boss-prime-long__r1', tick=100, time='2026-12-30T00:00:02Z', kind='combat', data=dict(kind='projectile-hit', damage=3200)),
            dict(id='boss-prime-long__r1', tick=4410, time='2026-12-30T00:01:15Z', kind='boss-metrics', data=dict(
                bossHits=1200, bodyDamage=28010, handDamage=3000, envDamage=0, initialLife=28000,
                injuries=12, lostLife=300, closeTicks=60, meanRange=220.0, turns=25, potions=2,
                elapsedTicks=4400, zeroInputPct=0.0)),
            dict(id='boss-prime-long__r2', tick=10, time='2026-12-30T00:02:01Z', kind='boss-metrics', data=dict(
                bossHits=1250, bodyDamage=27000, handDamage=3200, envDamage=1100, initialLife=28000,
                injuries=16, lostLife=410, closeTicks=80, meanRange=210.0, turns=30, potions=1,
                elapsedTicks=4600, zeroInputPct=1.5)),
            dict(id='boss-prime-long__r3', tick=10, time='2026-12-30T00:04:01Z', kind='before', data=dict(life=400, max=400)),
            dict(id='boss-prime-long__r3', tick=400, time='2026-12-30T00:04:08Z', kind='combat', data=dict(kind='projectile-hit', damage=2500)),
            dict(id='boss-prime-long__r3', tick=420, time='2026-12-30T00:04:09Z', kind='boss-hurt', data=dict(
                age=410, damage=45, life=355, npc=128, x=2500.0, y=250.0, vx=4.5, vy=0.0, L=False, R=True, J=False, range=64.0, edgeDist=320.0)),
            dict(id='boss-prime-long__r3', tick=2810, time='2026-12-30T00:04:48Z', kind='boss-metrics', data=dict(
                bossHits=400, bodyDamage=9000, handDamage=1500, envDamage=0, initialLife=28000,
                injuries=22, lostLife=680, closeTicks=120, meanRange=160.0, turns=18, potions=1,
                elapsedTicks=2800, zeroInputPct=12.4, controllerDeaths=1)),
        ]
        rep = report(r1, r2, r3)
        rep.update(runId='20261230-070000-11223344', seconds=180.0, buildCached=True, buildSeconds=0.0,
                   commit='abcdef1', summary=dict(PASS=2, FAIL=1), bootRetries=1,
                   bootRetryReasons=['client boot/join timeout (>60s)'],
                   timings=dict(compile=0.0, boot=18.5, run=160.2, report=0.3))
        md_lines = enrich(rep, traces, self.folder)
        self.assertEqual(rep['repeatSummary'][0]['passed'], 2)
        self.assertEqual(rep['repeatSummary'][0]['total'], 3)
        self.assertIn('## 多轮稳定性统计 (Repeat)', '\n'.join(md_lines))
        brief = render_brief(rep, traces, folder=self.folder)
        self.assertIn('Timings: compile=0.0s · boot=18.5s · run=160.2s · report=0.3s · bootRetries=1', brief)
        self.assertIn('## 多轮稳定性统计 (Repeat)', brief)
        self.assertIn('2/3 (66.7%)', brief)
        self.assertIn('zero_LRJ=12.4%', brief)
        self.assertIn('ctrlDeaths=1', brief)
        self.assertIn('- DPS/10s:', brief)
        self.assertIn('+410t -45hp (hp=355) pos=(2500.0,250.0)', brief)
        # Baseline Delta table works even across different sourceHash and FAIL->PASS transitions
        old_rep = report(scenario('boss-prime-long', 'FAIL', suite='combat', ticks=2878,
                                  metrics=dict(kind='boss', bodyDmg=8486, injuries=24, potions=1)))
        new_rep = report(scenario('boss-prime-long', 'PASS', suite='combat', ticks=4514,
                                  metrics=dict(kind='boss', bodyDmg=28022, injuries=15, potions=2)))
        new_rep['sourceHash'] = 'b'
        enrich(new_rep, [], self.folder, old_rep)
        brief_delta = render_brief(new_rep, [])
        self.assertIn('## 基线对照 Delta', brief_delta)
        self.assertIn('FAIL→PASS', brief_delta)
        self.assertIn('injuries: 24→15 (-9)', brief_delta)

    def test_semantic_hurts_rerun_cmd_window_history_and_compare(self):
        from analysis_report import format_rerun_cmd, render_window, render_history, render_compare

        rep_custom = dict(world='master-post-golem', difficulty='expert',
                          extraMods=[dict(name='MagicStorage', autoDep=False), dict(name='DepLib', autoDep=True)])
        cmd = format_rerun_cmd(rep_custom, dict(id='boss-duke-long', suite='combat'))
        self.assertEqual(cmd, './scripts/live-test.ps1 -Case boss-duke-long -World master-post-golem -Difficulty expert -ExtraMods MagicStorage')
        self.assertEqual(format_rerun_cmd(dict(world='放松苔原', difficulty='master'), dict(id='flat', suite='movement')),
                         './scripts/live-test.ps1 -Case flat')

        traces_a = [
            dict(id='boss-duke-long', tick=100, time='2027-01-02T00:00:00Z', kind='received', data=dict(text='击败猪龙鱼公爵')),
            dict(id='boss-duke-long', tick=124, time='2027-01-02T00:00:01Z', kind='boss-state',
                 data=dict(age=24, hp=500, e1=100000, x=250.0, y=240.0, vx=10.0, vy=0.0, targetX=265.0, targetY=235.0,
                           L=False, R=True, J=True, D=True, wing=140.0, ground=False, phase='p1', range=240.0)),
            dict(id='boss-duke-long', tick=180, time='2027-01-02T00:00:02Z', kind='boss-hurt',
                 data=dict(age=80, damage=95, life=405, npc=17, npcType=371, npcName='DetonatingBubble', projectile=0,
                           x=255.0, y=240.0, vx=9.0, vy=0.0, targetX=262.0, targetY=236.0, L=False, R=True, J=True, D=True,
                           wing=120.0, dashCd=0, phase='p1', range=120.0, edgeDist=80.0)),
            dict(id='boss-duke-long', tick=220, time='2027-01-02T00:00:03Z', kind='boss-hurt',
                 data=dict(age=120, damage=120, life=285, npc=-1, projectile=386, projName='Cthulunado',
                           x=260.0, y=230.0, vx=8.0, vy=-2.0, L=False, R=True, J=False, D=False,
                           wing=90.0, dashCd=0, phase='p2', range=180.0, edgeDist=160.0)),
            dict(id='boss-duke-long', tick=300, time='2027-01-02T00:00:04Z', kind='boss-metrics',
                 data=dict(bossHits=400, bodyDamage=70000, handDamage=1200, initialLife=100000,
                           injuries=2, projInjuries=1, lostLife=215, potions=8, elapsedTicks=600, zeroInputPct=0.5, meanRange=260.0)),
            dict(id='boss-duke-long', tick=300, time='2027-01-02T00:00:04Z', kind='result', data=dict(status='FAIL', reason='ai-death')),
        ]
        rep_a = report(scenario('boss-duke-long', 'FAIL', suite='combat', entry='goal', phase='execution', ticks=200, reason='ai-death'))
        rep_a.update(runId='20270102-100000-aaaaaaaa', world='master-post-golem', difficulty='master', sourceHash='1111aaaa2222', commonHash='aaaa1111bbbb')
        brief_a = render_brief(rep_a, traces_a)
        self.assertIn('DetonatingBubble(371)×1', brief_a)
        self.assertIn('Cthulunado(386)×1', brief_a)
        self.assertIn('in=RJD', brief_a)
        self.assertIn('-World master-post-golem', brief_a)

        win_txt = render_window(rep_a, traces_a, case_id='boss-duke-long', around_injury=-1)
        self.assertIn('Cthulunado(386)', win_txt)
        self.assertIn('in=RJD', win_txt)
        win_sec = render_window(rep_a, traces_a, case_id='boss-duke-long', window='0s..2s')
        self.assertIn('DetonatingBubble(371)', win_sec)
        win_tail = render_window(rep_a, traces_a, case_id='boss-duke-long', tail_seconds=2)
        self.assertIn('RESULT FAIL', win_tail)

        # History & Compare across two saved run folders
        run_a = self.folder / '20270102-100000-aaaaaaaa'
        run_b = self.folder / '20270102-101000-bbbbbbbb'
        run_a.mkdir()
        run_b.mkdir()
        enrich(rep_a, traces_a, run_a)
        (run_a / 'report.json').write_text(json.dumps(rep_a), 'utf8')
        (run_a / 'events.jsonl').write_text('\n'.join(map(json.dumps, traces_a)) + '\n', 'utf8')

        traces_b = [
            dict(id='boss-duke-long', tick=100, time='2027-01-02T00:10:00Z', kind='received', data=dict(text='击败猪龙鱼公爵')),
            dict(id='boss-duke-long', tick=180, time='2027-01-02T00:10:02Z', kind='boss-hurt',
                 data=dict(age=80, damage=95, life=405, npc=17, npcType=371, npcName='DetonatingBubble', projectile=0,
                           x=255.0, y=240.0, vx=9.0, vy=0.0, L=False, R=True, J=True, D=True,
                           wing=120.0, dashCd=0, phase='p1', range=120.0, edgeDist=80.0)),
            dict(id='boss-duke-long', tick=300, time='2027-01-02T00:10:04Z', kind='boss-metrics',
                 data=dict(bossHits=600, bodyDamage=100000, handDamage=1800, initialLife=100000,
                           injuries=1, projInjuries=0, lostLife=95, potions=9, elapsedTicks=500, zeroInputPct=0.2, meanRange=280.0)),
            dict(id='boss-duke-long', tick=300, time='2027-01-02T00:10:04Z', kind='result', data=dict(status='PASS', reason='')),
        ]
        rep_b = report(scenario('boss-duke-long', 'PASS', suite='combat', entry='goal', phase='execution', ticks=200))
        rep_b.update(runId='20270102-101000-bbbbbbbb', world='master-post-golem', difficulty='master', sourceHash='2222bbbb3333', commonHash='bbbb2222cccc')
        enrich(rep_b, traces_b, run_b)
        (run_b / 'report.json').write_text(json.dumps(rep_b), 'utf8')
        (run_b / 'events.jsonl').write_text('\n'.join(map(json.dumps, traces_b)) + '\n', 'utf8')

        hist = render_history(self.folder, case_id='boss-duke-long', limit=5)
        self.assertIn('20270102-101000-bbbbbbbb', hist)
        self.assertIn('100.0%', hist)
        self.assertIn('DetonatingBubble(371)×1', hist)

        cmp_txt = render_compare(run_a, run_b, case_id='boss-duke-long')
        self.assertIn('FAIL (AI_DEATH) → PASS (PASS)', cmp_txt)
        self.assertIn('|primaryRatio|70.0|100.0|+30.0|', cmp_txt)
        self.assertIn('|Cthulunado(386)|1|0|-1|', cmp_txt)

    def test_id_names_alerts_targets_adaptive_dps_phase_folding_and_field_view(self):
        from analysis_report import render_window

        traces = [
            dict(id='boss-moon-lord', tick=0, time='2027-01-02T00:00:00Z', kind='before', data=dict(life=500, max=500)),
            dict(id='boss-moon-lord', tick=10, time='2027-01-02T00:00:00Z', kind='received', data=dict(text='击败月球领主')),
            # Contiguous phase intervals: eyes (0..1200t = 20s), core (1200..2400t = 20s), death-anim flip back to eyes (2400t = +0.4s)
            dict(id='boss-moon-lord', tick=10, time='2027-01-02T00:00:00Z', kind='boss-state',
                 data=dict(age=0, hp=500, e1=120000, x=2500.0, y=240.0, vx=10.0, vy=0.0, wing=150.0, ground=False,
                           phase='eyes', progress=3, potionCd=0, firing=True, ctrlDead=False, debuffs=[145])),
            dict(id='boss-moon-lord', tick=1210, time='2027-01-02T00:00:20Z', kind='boss-state',
                 data=dict(age=1200, hp=200, e1=120000, x=2520.0, y=240.0, vx=10.0, vy=0.0, wing=150.0, ground=False,
                           phase='core', potionCd=0, firing=False, ctrlDead=True, debuffs=[145, 9999])),
            dict(id='boss-moon-lord', tick=15000, time='2027-01-02T00:04:10Z', kind='boss-state',
                 data=dict(age=14990, hp=350, e1=0, x=2530.0, y=240.0, vx=5.0, vy=0.0, wing=150.0, ground=False,
                           phase='eyes', potionCd=600, firing=True, ctrlDead=False, debuffs=[])),
            dict(id='boss-moon-lord', tick=600, time='2027-01-02T00:00:10Z', kind='combat',
                 data=dict(kind='projectile-hit', damage=80000, npcType=397, npc=2)),
            dict(id='boss-moon-lord', tick=13000, time='2027-01-02T00:03:36Z', kind='combat',
                 data=dict(kind='projectile-hit', damage=120000, npcType=398, npc=1)),
            dict(id='boss-moon-lord', tick=1250, time='2027-01-02T00:00:21Z', kind='boss-hurt',
                 data=dict(age=1240, damage=90, life=180, potionCd=0, potions=6, ctrlDead=True, debuffs=[145],
                           npc=-1, projectile=462, x=2520.0, y=240.0, vx=8.0, vy=0.0, L=False, R=True, J=False, D=False,
                           wing=140.0, dashCd=0, phase='core', range=300.0, edgeDist=200.0)),
            dict(id='boss-moon-lord', tick=15000, time='2027-01-02T00:04:10Z', kind='boss-metrics',
                 data=dict(bossHits=500, bodyDamage=120000, handDamage=80000, initialLife=120000,
                           injuries=1, projInjuries=1, lostLife=90, potions=6, elapsedTicks=15000,
                           firingPct=88.5, missedHealTicks=95, missedHealCtrlDeadTicks=95, zeroInputPct=0.2, meanRange=400.0)),
            dict(id='boss-moon-lord', tick=15000, time='2027-01-02T00:04:10Z', kind='id-names',
                 data=dict(npc={'397': 'MoonLordHand', '398': 'MoonLordCore'}, proj={'462': 'PhantasmalBolt'},
                           buff={'145': 'MoonLeech', '9999': 'ModdedHex'})),
            dict(id='boss-moon-lord', tick=15000, time='2027-01-02T00:04:10Z', kind='result', data=dict(status='PASS', reason='')),
        ]
        rep = report(scenario('boss-moon-lord', 'PASS', suite='boss-full', entry='goal', phase='execution', ticks=15000))
        brief = render_brief(rep, traces, case_ids=['boss-moon-lord'])
        self.assertIn('fire=88.5%', brief)
        self.assertIn('missedHeal=95t (ctrlDead=95t)', brief)
        self.assertIn('MoonLeech(145)×2', brief)
        self.assertIn('ModdedHex(9999)×1', brief)
        self.assertIn('- Targets: MoonLordCore(398):120000(60%, 1h) | MoonLordHand(397):80000(40%, 1h)', brief)
        self.assertIn('- DPS/20s:', brief)
        self.assertIn('200-220s:', brief)
        self.assertIn('PhantasmalBolt(462)×1', brief)
        self.assertIn('cd=0 ctrlDead db=[MoonLeech(145)]', brief)
        # Contiguous phase durations: eyes ~20.4s (NOT inflated to 250s!)
        self.assertIn('eyes:20.4s', brief)

        win = render_window(rep, traces, case_id='boss-moon-lord', window='0..1300')
        self.assertIn('cd=0', win)
        self.assertIn('ctrlDead', win)
        self.assertIn('ModdedHex(9999)', win)

        # Legacy shield-100 / shield-64 collapse into discrete 'shield'
        pillar_traces = [
            dict(id='boss-pillar-vortex', tick=0, time='2027-01-02T00:00:00Z', kind='before', data=dict(life=500, max=500)),
            dict(id='boss-pillar-vortex', tick=24, time='2027-01-02T00:00:01Z', kind='boss-state', data=dict(age=24, x=100.0, y=100.0, phase='shield-100')),
            dict(id='boss-pillar-vortex', tick=48, time='2027-01-02T00:00:02Z', kind='boss-state', data=dict(age=48, x=101.0, y=100.0, phase='shield-64')),
            dict(id='boss-pillar-vortex', tick=72, time='2027-01-02T00:00:03Z', kind='boss-state', data=dict(age=72, x=102.0, y=100.0, phase='exposed')),
        ]
        rep_p = report(scenario('boss-pillar-vortex', 'FAIL', suite='boss-full', entry='goal', phase='execution', ticks=72, reason='dead'))
        brief_p = render_brief(rep_p, pillar_traces)
        self.assertIn('- Phases: shield:0.8s hurts=0(0hp) | exposed:0.4s hurts=0(0hp)', brief_p)
        self.assertNotIn('shield-100', brief_p)

        # Field tactical view for Moon events
        moon_traces = [
            dict(id='pumpkin-night', tick=10, time='2027-01-02T00:00:00Z', kind='combat', data=dict(kind='item-hit', damage=5000, npcType=325)),
            dict(id='pumpkin-night', tick=20, time='2027-01-02T00:00:01Z', kind='combat', data=dict(kind='hurt', damage=60, projectile=329)),
            dict(id='pumpkin-night', tick=30, time='2027-01-02T00:00:02Z', kind='moon-drop', data=dict(item=1835, Name='Spooky Wood', stack=42)),
            dict(id='pumpkin-night', tick=40, time='2027-01-02T00:00:03Z', kind='field',
                 data=dict(peakWave=8, peakPoints=420, fieldHits=200, fieldDamage=50000, fieldHurt=60, fieldDeaths=0, controllerDeaths=0, potions=11, bossKills=2)),
        ]
        rep_m = report(scenario('pumpkin-night', 'FAIL', suite='combat', entry='goal', phase='execution', ticks=32000, reason='insufficient'))
        brief_m = render_brief(rep_m, moon_traces)
        self.assertIn('- Field Tactical: wave=8 | score=420', brief_m)
        self.assertIn('bossKills=2', brief_m)
        self.assertIn('- Event Drops: Spooky Wood×42', brief_m)
        self.assertIn('- Targets: MourningWood(325):5000(100%, 1h)', brief_m)
        self.assertIn('- Field Hurts: FlamingWood(329)×1', brief_m)


if __name__ == '__main__':
    unittest.main()
