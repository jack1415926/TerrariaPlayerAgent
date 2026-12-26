import json
import tempfile
import unittest
from pathlib import Path
from types import SimpleNamespace
from unittest.mock import patch

import run


class RunnerTests(unittest.TestCase):
    def setUp(self):
        self.args = SimpleNamespace(suite='all', case=None, retry=False, report=False)

    def test_selection(self):
        cases = run.select(self.args)
        self.assertEqual(len(cases), len({c['id'] for c in cases}))
        self.args.suite = 'combat,movement'
        self.assertEqual({c['suite'] for c in run.select(self.args)}, {'combat','movement'})
        self.args.case = 'life'
        self.assertEqual([c['id'] for c in run.select(self.args)], ['life'])
        self.args.case = '../missing'
        with self.assertRaises(ValueError):
            run.select(self.args)

    def test_online_requires_separate_opt_in(self):
        self.assertFalse(any(t["suite"] in ("model","protocol","soak") for t in run.select(self.args)))
        self.args.allow_online = False
        self.args.suite = 'model'
        cases = run.select(self.args)
        with self.assertRaises(ValueError):
            run.model_enabled(self.args, cases)
        self.args.allow_online = True
        with patch.dict(run.os.environ, {}, clear=True):
            with self.assertRaises(ValueError):
                run.model_enabled(self.args, cases)
        with patch.dict(run.os.environ, TPA_API_KEY='dummy'):
            self.assertTrue(run.model_enabled(self.args, cases))
            self.args.suite = 'all'
            with self.assertRaises(ValueError):
                run.model_enabled(self.args, cases)

    def test_diagnostics_ignore_foreign_launch_and_exception_text(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            log = root / 'tModLoader-Logs' / 'server.log'
            log.parent.mkdir()
            log.write_text('Launch Parameters: run-1\nSystem.Exception: private\n   at TerrariaPlayerAgent.Example.Run()')
            self.assertFalse(run.diagnostic_frames(root, Path('run-2'), 'server'))
            frames = run.diagnostic_frames(root, Path('run-1'), 'server')
            self.assertEqual(frames, [dict(exception='System.Exception', frame='at TerrariaPlayerAgent.Example.Run()')])

    def test_retry(self):
        with tempfile.TemporaryDirectory() as tmp, patch.object(run, 'BASE', Path(tmp)):
            folder = Path(tmp) / 'run'
            folder.mkdir()
            results = [dict(id=i, status=s) for i,s in zip(['flat','fruit','life'],['PASS','SKIP','ERROR'])]
            (folder / 'report.json').write_text(json.dumps(dict(results=results)))
            self.args.retry = True
            self.assertEqual([c['id'] for c in run.select(self.args)], ['life'])

    def test_exit_code(self):
        self.assertEqual(run.exit_code([]), 2)
        for status in ('TIMEOUT','BLOCKED','FAIL','SKIP','INCONCLUSIVE'):
            self.assertEqual(run.exit_code([dict(status=status)]), 1)
        self.assertEqual(run.exit_code([dict(status='PASS')]), 0)
        self.assertEqual(run.exit_code([dict(status='ERROR')]), 2)


if __name__ == '__main__':
    unittest.main()
