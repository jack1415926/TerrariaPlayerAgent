import json
import tempfile
import unittest
from datetime import datetime, timedelta, timezone
from pathlib import Path

from analysis_report import enrich


def scenario(name, status='PASS', **data):
    return dict(id=name, status=status, suite='control', **data)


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


if __name__ == '__main__':
    unittest.main()
