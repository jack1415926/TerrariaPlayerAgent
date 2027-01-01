import json
import tempfile
import unittest
from pathlib import Path
from types import SimpleNamespace
from unittest.mock import patch

import run
import trace_io


class WorkflowTests(unittest.TestCase):
    def test_cause_is_distinct_from_verdict(self):
        for status, phase, reason, code in [
            ('FAIL', 'execution', 'ai-death: stopped=True', 'AI_DEATH'),
            ('FAIL', 'execution', 'boss-despawn: stopped=True', 'BOSS_DESPAWN'),
            ('FAIL', 'execution', 'aiDead=False, controllerDead=True', 'CONTROLLER_DEATH'),
            ('FAIL', 'continuity', 'original order interrupted', 'GOAL_LOST'),
            ('FAIL', 'evidence', 'primary damage direct=0', 'ATTRIBUTION_MISMATCH'),
            ('ERROR', 'execution', "Game exited early {'client2': 1}", 'CLIENT_CRASH'),
            ('ERROR', 'execution', "Game exited early {'server': 1}", 'SERVER_CRASH'),
            ('BLOCKED', 'settle', 'unexpected buff', 'FIXTURE_INVALID'),
            ('TIMEOUT', 'execution', 'Watchdog', 'FRAMEWORK_TIMEOUT'),
            ('TIMEOUT', 'execution', 'Expected change absent', 'OBSERVATION_TIMEOUT'),
            ('INCONCLUSIVE', 'evidence', '', 'EVIDENCE_MISSING')
        ]:
            with self.subTest(reason=reason):
                row = dict(status=status, phase=phase, reason=reason)
                self.assertEqual(run.reason_code(row), code)
                self.assertEqual(row['status'], status)
        self.assertEqual(run.reason_code(dict(status='FAIL', phase='continuity',
            replies='目标离开本次战斗范围。')), 'TARGET_OUT_OF_RANGE')

    def test_fixture_selection(self):
        rows = run.catalog_rows()
        selected, _ = run.changed_selection(rows, ['tools/Gameplay.LiveTest/BossFixture.cs'], [])
        self.assertEqual({r['id'] for r in selected}, {r['id'] for r in rows if r['setup']=='boss'})
        self.assertTrue({'boss-golem', 'boss-duke-long', 'boss-empress', 'boss-cultist', 'boss-moon-lord'}
                        <= {r['id'] for r in selected})

    def test_archive_replay_and_partial_tail(self):
        with tempfile.TemporaryDirectory() as temp:
            folder = Path(temp)
            events = [dict(kind=k, data=d, id='boss-eye', time='2026-01-01T00:00:00Z', tick=i)
                      for i, (k, d) in enumerate([
                          ('boss-state', dict(range=88)),
                          ('position', dict(x=32, y=80, statLife=200)),
                          ('boss-hurt', dict(x=2, y=5, damage=10, projectile=100))])]
            path = folder/'events.jsonl'
            path.write_text('\n'.join(map(json.dumps, events))+'\n{', 'utf8')
            trace_io.compress(folder)
            self.assertFalse(path.exists())
            self.assertEqual(run.evidence.records(path), events+[None])
            run.replay(folder, 'boss-eye')
            html = (folder/'replay-boss-eye.html').read_text('utf8')
            self.assertIn('"x": 2.0, "y": 5.0', html)
            self.assertIn('"damage": 10', html)
            self.assertNotIn('__DATA__', html)
            with self.assertRaises(ValueError):
                run.replay(folder, '../case')

    def test_resume_skips_conclusive_and_rejects_drift(self):
        with tempfile.TemporaryDirectory() as temp, patch.object(run,'BASE',Path(temp)), patch.object(
                run, 'serial_key', return_value=dict(source='s')) as key:
            args = SimpleNamespace(repeat=1, extra_mods=None, allow_online=False, resume=None,
                                   difficulty='master', fail_fast=False)
            cases = [dict(id=n, suite='combat') for n in ('one','two','three')]
            calls = []
            def launch(args, selected):
                case, = selected
                calls.append(case['id'])
                args.last_run = f'20270101-010101-{len(calls):08d}'
                folder = run.BASE/args.last_run
                folder.mkdir()
                status = ['PASS','FAIL','ERROR','PASS'][len(calls)-1]
                report = dict(runId=args.last_run, sourceHash='s', difficulty='master',
                              runState='ERROR' if status=='ERROR' else 'completed',
                              results=[dict(case, status=status)])
                (folder/'cases.json').write_text(json.dumps(selected))
                (folder/'report.json').write_text(json.dumps(report))
                return run.exit_code(report['results'])
            with patch.object(run, 'run', side_effect=launch), patch('builtins.print'):
                self.assertEqual(run.serial(args,cases), 2)
                args.resume = next((run.BASE/'.queues').glob('*.json')).stem
                self.assertEqual(run.serial(args,cases), 1)
                self.assertEqual(calls, ['one','two','three','three'])
                key.return_value = dict(source='new')
                with self.assertRaises(ValueError):
                    run.serial(args,cases)

    def test_no_implicit_online_or_dependent_queue(self):
        args = SimpleNamespace(repeat=1, extra_mods=None, allow_online=False)
        for case in (dict(suite='model'), dict(suite='combat', requires='first')):
            with self.assertRaises(ValueError):
                run.serial(args, [case])
