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

    def test_full_kill_heartbeat(self):
        with tempfile.TemporaryDirectory() as tmp:
            log = Path(tmp) / 'events.jsonl'
            ids = {'boss-eye-long__r1'}
            log.write_bytes(b'{"kind":"boss-state","id":"boss-eye"}\n{"kind":"boss-state",')
            offset, fresh = run.boss_heartbeat(log, 0, ids)
            self.assertFalse(fresh)
            with log.open('ab') as f:
                f.write(b'"id":"boss-eye-long__r1"}\n')
            offset, fresh = run.boss_heartbeat(log, offset, ids)
            self.assertTrue(fresh)
            self.assertFalse(run.boss_heartbeat(log, offset, ids)[1])
        with self.assertRaises(ValueError):
            row = next(c for c in run.catalog_rows() if c['id'] == 'boss-eye-long')
            run.validate_catalog_row(dict(row, limit=18100), set())

    def test_resolved_combat_contracts(self):
        catalog = {row['id']: row for row in run.catalog_rows()}
        for name in run.evidence.FULL_KILL_BOSSES:
            self.assertEqual(catalog[name]['contract'], run.evidence.KILL_DEFAULTS)
        self.assertTrue(catalog['boss-laser']['contract']['requireOriginalGoal'])
        self.assertNotIn('requireOriginalGoal', catalog['boss-prime-post']['contract'])
        self.assertNotIn('frost-late', catalog)
        for name in run.evidence.NIGHT_MOONS:
            contract = catalog[name]['contract']
            self.assertEqual(contract['minBossKills'], 1)
            self.assertNotIn('minWave', contract)
            with self.assertRaises(ValueError):
                run.validate_catalog_row(dict(catalog[name], contract=dict(contract, minBossKills=0)), set())
        moon = catalog['pumpkin-waves']
        self.assertEqual(moon['contract']['minWave'], 2)
        for key, bad in (('minWave', 0), ('observationTicks', moon['limit'])):
            with self.assertRaises(ValueError):
                run.validate_catalog_row(dict(moon, contract={**moon['contract'], key: bad}), set())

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
        self.assertEqual([c['id'] for c in cases], ['model-take'])
        self.args.max_cases = 2
        self.assertEqual([c['id'] for c in run.select(self.args)], ['model-take', 'model-quantity'])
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

    def test_build_cache_hit_corrupt_and_lru_eviction(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            pkg = root / 'TerrariaPlayerAgent.tmod'
            pkg.write_bytes(b'fake-tmod-payload')
            log = root / 'build.log'
            log.write_text('ok', 'utf8')
            sha = run.hashlib.sha256(pkg.read_bytes()).hexdigest()
            c1 = run.cache_dir_for(root, 'a' * 64, '1' * 64)
            run.save_cached_tmod(c1, pkg, log, 'a' * 64, '1' * 64, sha, 12.3, limit=2)
            hit = run.load_cached_tmod(c1, 'a' * 64, '1' * 64)
            self.assertIsNotNone(hit)
            self.assertEqual(hit[1], sha)
            self.assertIsNone(run.load_cached_tmod(c1, 'b' * 64, '1' * 64))
            # Corrupt cached payload must invalidate cache.
            (c1 / 'TerrariaPlayerAgent.tmod').write_bytes(b'corrupted')
            self.assertIsNone(run.load_cached_tmod(c1, 'a' * 64, '1' * 64))
            # LRU eviction keeps newest limit entries.
            c2 = run.cache_dir_for(root, 'c' * 64, '1' * 64)
            c3 = run.cache_dir_for(root, 'd' * 64, '1' * 64)
            run.save_cached_tmod(c2, pkg, log, 'c' * 64, '1' * 64, sha, 1.0, limit=2)
            run.os.utime(c1 / 'meta.json', (100, 100))
            run.os.utime(c2 / 'meta.json', (200, 200))
            run.save_cached_tmod(c3, pkg, log, 'd' * 64, '1' * 64, sha, 1.0, limit=2)
            self.assertFalse(c1.exists())
            self.assertTrue(c2.exists() and c3.exists())

    def test_fast_and_changed_selection(self):
        catalog = run.catalog_rows()
        self.args.suite = 'combat'
        self.args.fast = True
        fast_combat = run.select(self.args)
        self.assertTrue(all(not run.is_slow(c) for c in fast_combat))
        self.assertNotIn('guard-night', {c['id'] for c in fast_combat})
        cases, notes = run.changed_selection(catalog, changed_paths=['Common/FishingOrder.cs'], json_ids=set())
        self.assertEqual({c['suite'] for c in cases}, {'fishing'})
        self.assertFalse(notes)
        approaches, _ = run.changed_selection(catalog, changed_paths=['Common/Multiplayer/WorkApproach.cs'], json_ids=set())
        self.assertEqual({c['suite'] for c in approaches},
                         {'construction', 'engineering', 'wiring', 'liquid', 'storage', 'shop'})
        cases2, notes2 = run.changed_selection(
            catalog,
            changed_paths=['Common/FishingOrder.cs', 'Common/BuiltInAgent/BuiltInAgentSystem.cs'],
            json_ids={'boss-laser'}
        )
        self.assertIn('boss-laser', {c['id'] for c in cases2})
        self.assertNotIn('protocol', {c['suite'] for c in cases2})
        self.assertTrue(any('-Suite protocol' in n for n in notes2))

    def test_validate_catalog_row_catches_schema_errors(self):
        base = dict(id='sample-one', suite='combat', command='x', expect='y', entry='goal', setup='flat', limit=100)
        run.validate_catalog_row(base, set())
        with self.assertRaises(ValueError):
            run.validate_catalog_row(dict(base, entry='bogus'), set())
        with self.assertRaises(ValueError):
            run.validate_catalog_row(dict(base, expectedInteraction=dict(messages=1)), set())
        with self.assertRaises(ValueError):
            run.validate_catalog_row(dict(base, limit=0), set())
        with self.assertRaises(ValueError):
            run.validate_catalog_row(dict(base, handler='nonexistent'), set())
        with self.assertRaises(ValueError):
            run.validate_catalog_row(dict(base, contract=dict(unknownKey=True)), set())
        with self.assertRaises(ValueError):
            run.validate_catalog_row(dict(base, contract=dict(preserveBag='yes')), set())
        with self.assertRaises(ValueError):
            run.validate_catalog_row(dict(base, contract=dict(minPrimaryDamageRatio=1.5)), set())
        with self.assertRaises(ValueError):
            run.validate_catalog_row(dict(base, contract=dict(consumeItem=dict(type=29))), set())
        with self.assertRaises(ValueError):
            run.validate_catalog_row(dict(base, contract=dict(requireVisitorDenied=0)), set())
        run.validate_catalog_row(dict(base, contract=dict(minPrimaryDamageRatio=0.9, requireVisitorDenied=2)), set())

    def test_static_harness_checks_and_expand_repeats(self):
        catalog = run.catalog_rows()
        errs, _ = run.static_harness_checks(catalog)
        self.assertEqual(errs, [])
        bad_mp2 = [dict(id='mp2-orphan', suite='mp2', command='x', expect='y', entry='goal', setup='flat', limit=100,
                        handler='mp2', contract=dict(requireVisitorDenied=True))]
        bad_errs, _ = run.static_harness_checks(bad_mp2)
        self.assertTrue(any('requires' in e for e in bad_errs))
        self.assertTrue(any('Mp2.cs' in e for e in bad_errs))
        # Repeat expansion
        prime = [c for c in catalog if c['id'] == 'boss-prime-long']
        rep3 = run.expand_repeats(prime, 3)
        self.assertEqual([c['id'] for c in rep3], ['boss-prime-long__r1', 'boss-prime-long__r2', 'boss-prime-long__r3'])
        self.assertTrue(all(c['baseId'] == 'boss-prime-long' and c['repeatTotal'] == 3 for c in rep3))
        # mp2 bootstrap stays single while dependent cases repeat
        mp2_sel = [c for c in catalog if c['id'] in ('mp2-late-join', 'mp2-boss-coop')]
        mp2_rep = run.expand_repeats(mp2_sel, 2)
        self.assertEqual([c['id'] for c in mp2_rep], ['mp2-late-join', 'mp2-boss-coop__r1', 'mp2-boss-coop__r2'])
        self.assertTrue(all(c['requires'] == 'mp2-late-join' for c in mp2_rep[1:]))
        # Paired dependencies repeat together
        pair = [c for c in catalog if c['id'] in ('goblins', 'event-supply')]
        pair_rep = run.expand_repeats(pair, 2)
        self.assertEqual([c['id'] for c in pair_rep], ['goblins__r1', 'event-supply__r1', 'goblins__r2', 'event-supply__r2'])
        self.assertEqual(pair_rep[3]['requires'], 'goblins__r2')
        # Disallowed suites
        with self.assertRaises(ValueError):
            run.expand_repeats([c for c in catalog if c['id'] == 'disk-reload'], 2)

    def test_mp2_isolated_from_all_and_prune_runs(self):
        all_cases = run.select(self.args)
        self.assertFalse(any(c['suite'] == 'mp2' for c in all_cases))
        self.args.suite = 'mp2'
        mp2_cases = run.select(self.args)
        self.assertGreaterEqual(len(mp2_cases), 4)
        self.assertTrue(all(c['suite'] == 'mp2' for c in mp2_cases))
        with tempfile.TemporaryDirectory() as tmp, patch.object(run, 'BASE', Path(tmp)):
            base = Path(tmp)
            for idx, name in enumerate(('20261229-010000-aaaaaaaa', '20261229-020000-bbbbbbbb', '20261229-030000-cccccccc')):
                d = base / name
                (d / run.MOD / 'bin').mkdir(parents=True)
                (d / run.MOD / 'obj').mkdir(parents=True)
                (d / run.MOD / 'bin' / 'a.dll').write_bytes(b'12345')
                (d / 'manifest.json').write_text(json.dumps(dict(runId=name)), 'utf8')
                (d / 'report.json').write_text('{}', 'utf8')
            cleaned, freed = run.prune_runs(keep=1)
            self.assertEqual(cleaned, 2)
            self.assertGreaterEqual(freed, 10)
            self.assertFalse((base / '20261229-010000-aaaaaaaa' / run.MOD / 'bin').exists())
            self.assertTrue((base / '20261229-010000-aaaaaaaa' / 'report.json').is_file())
            self.assertTrue((base / '20261229-030000-cccccccc' / run.MOD / 'bin').is_dir())

    def test_tmod_reader_and_extra_mods_dependency_resolution(self):
        import struct
        import mods

        def w7(text):
            raw = text.encode('utf8')
            n, out = len(raw), bytearray()
            while True:
                b = n & 0x7F
                n >>= 7
                out.append(b | (0x80 if n else 0))
                if not n:
                    break
            return bytes(out) + raw

        def make_tmod(path, name, ver, tml_ver, refs=()):
            info = bytearray()
            if refs:
                info += w7('modReferences')
                for ref in refs:
                    info += w7(ref)
                info += w7('')
            info += w7('')
            buf = bytearray(b'TMOD') + w7(tml_ver) + bytes(20 + 256 + 4) + w7(name) + w7(ver)
            buf += struct.pack('<i', 1) + w7('Info') + struct.pack('<ii', len(info), len(info)) + info
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(buf)

        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            make_tmod(root / 'dep/BaseLib.tmod', 'BaseLib', '1.0.0', '2025.7.3.0')
            make_tmod(root / 'old/CoolMod.tmod', 'CoolMod', '0.5.0', '2022.9.47.0')  # legacy 1.4.3 skipped
            make_tmod(root / 'new/CoolMod.tmod', 'CoolMod', '2.1.0', '2026.10.3.1', refs=['BaseLib@1.0.0'])
            resolved = mods.resolve_extra_mods(['CoolMod'], root, root, mod_roots=[root])
            self.assertEqual([(m['name'], m['autoDep']) for m in resolved], [('BaseLib', True), ('CoolMod', False)])
            self.assertEqual(resolved[1]['version'], '2.1.0')
            with self.assertRaises(FileNotFoundError):
                mods.resolve_extra_mods(['MissingMod'], root, root, mod_roots=[root])

    def test_lock_owner_metadata_and_rerun_failed_and_boss_brief_diagnostics(self):
        import analysis_report
        import lifecycle

        with tempfile.TemporaryDirectory() as tmp:
            base = Path(tmp)
            job1 = lifecycle.Job(base, metadata=dict(cases=['boss-plantera'], totalCases=1, startedAt='2026-12-30T19:00:00'))
            job1.set_metadata(outDir='20261230-190000-12345678')
            try:
                with self.assertRaises(RuntimeError) as ctx:
                    lifecycle.Job(base, wait_seconds=0)
                msg = str(ctx.exception)
                self.assertIn('boss-plantera', msg)
                self.assertIn('20261230-190000-12345678', msg)
            finally:
                job1.close()
            self.assertFalse((base / 'runner.lock.info').exists())

            # --rerun-failed dedupes repeated baseIds and targets requested run
            run_dir = base / '20261230-190000-deadbeef'
            run_dir.mkdir()
            rep = dict(results=[
                dict(id='boss-twins-dual', baseId='boss-twins-dual', status='PASS'),
                dict(id='boss-plantera__r1', baseId='boss-plantera', status='FAIL'),
                dict(id='boss-plantera__r2', baseId='boss-plantera', status='FAIL'),
            ])
            (run_dir / 'report.json').write_text(json.dumps(rep), 'utf8')
            with patch.object(run, 'BASE', base):
                a = SimpleNamespace(suite='all', case=None, retry=False, report=False, rerun_failed='latest')
                picked = run.select(a)
                self.assertEqual([c['id'] for c in picked], ['boss-plantera'])

        # Brief boss tactical diagnostics: projectile names, phase split, mobility summary, build fingerprint
        fake_report = dict(
            runId='20261230-190000-abcd1234', seconds=60.0, buildCached=True, commit='058a50fb',
            sha256='abcdef1234567890', sourceHash='fedcba0987654321',
            world='W', player='P', difficulty='master', transport='off',
            summary=dict(FAIL=1),
            results=[dict(id='boss-twins-dual', suite='combat', entry='goal', phase='execution',
                          status='FAIL', reason='Defeat not confirmed', ticks=3600)]
        )
        traces = [
            dict(id='boss-twins-dual', tick=100, kind='before', data=dict(life=400, max=400, x=40000, y=4064)),
            dict(id='boss-twins-dual', tick=700, kind='reply', data='[TPA] 已使用 强效治疗药水，已确认消耗及效果。'),
            dict(id='boss-twins-dual', tick=124, kind='boss-state', data=dict(age=24, x=2480.0, y=254.0, vx=18.5, vy=0.0, wing=90.0, ground=True, asphalt=True, phase='p1')),
            dict(id='boss-twins-dual', tick=2124, kind='boss-state', data=dict(age=2024, x=2550.0, y=232.0, vx=6.8, vy=-5.0, wing=50.0, ground=False, asphalt=False, phase='p2')),
            dict(id='boss-twins-dual', tick=200, kind='boss-hurt', data=dict(age=100, damage=50, life=430, npc=-1, projectile=96, x=2490.0, y=254.0, vx=18.0, vy=0.0, L=False, R=True, J=False, wing=100.0, phase='p1', range=380.0, edgeDist=160.0)),
            dict(id='boss-twins-dual', tick=2200, kind='boss-hurt', data=dict(age=2100, damage=85, life=200, npc=-1, projectile=101, x=2540.0, y=240.0, vx=6.7, vy=0.0, L=False, R=True, J=False, wing=40.0, phase='p2', range=240.0, edgeDist=640.0)),
            dict(id='boss-twins-dual', tick=3700, kind='boss-metrics', data=dict(
                bossHits=900, bodyDamage=45000, handDamage=0, dotDamage=300, envDamage=0, starDamage=1100,
                initialLife=59383, injuries=2, lostLife=135, closeTicks=10, meanRange=420.0, turns=8, potions=9,
                zeroInputPct=0.2, jumpLockTicks=4, elapsedTicks=3600)),
        ]
        brief = analysis_report.render_brief(fake_report, traces)
        self.assertIn('tmod=abcdef123456 src=fedcba098765', brief)
        self.assertIn('CursedFlame(96)×1', brief)
        self.assertIn('EyeFire(101)×1', brief)
        self.assertIn('asphalt=50%', brief)
        self.assertIn('potions@10.0s', brief)
        self.assertIn('p1:', brief)
        self.assertIn('p2:', brief)
        self.assertIn('jumpLock=4t', brief)
        self.assertIn('star=1100', brief)

    def test_sync_build_staging_preserves_mtime_and_obj_and_cleans_stale(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            src_a = root / 'src/a.cs'
            src_b = root / 'src/b.cs'
            src_a.parent.mkdir(parents=True)
            src_a.write_text('class A {}', 'utf8')
            src_b.write_text('class B {}', 'utf8')
            staging = root / 'staging'
            (staging / 'obj').mkdir(parents=True)
            obj_marker = staging / 'obj/cache.bin'
            obj_marker.write_bytes(b'keep-me')
            run.sync_build_staging(staging, {'Common/a.cs': src_a, 'Common/b.cs': src_b})
            mtime_a = (staging / 'Common/a.cs').stat().st_mtime_ns
            run.os.utime(staging / 'Common/a.cs', (1000, 1000))
            mtime_a_pinned = (staging / 'Common/a.cs').stat().st_mtime_ns
            # Second sync without modifying a.cs must preserve its mtime and obj/, while removing deleted b.cs
            run.sync_build_staging(staging, {'Common/a.cs': src_a})
            self.assertEqual((staging / 'Common/a.cs').stat().st_mtime_ns, mtime_a_pinned)
            self.assertNotEqual(mtime_a, 0)
            self.assertFalse((staging / 'Common/b.cs').exists())
            self.assertTrue(obj_marker.is_file())

    def test_checkpoint_world_validation_and_promotion(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            worlds = root / 'Worlds'
            worlds.mkdir()
            folder = root / 'run'
            saved = folder / run.MOD / '.local/tModLoader/Worlds'
            saved.mkdir(parents=True)
            (saved / 'src.wld').write_bytes(b'world-bytes-v1')
            (saved / 'src.twld').write_bytes(b'twld-bytes-v1')
            state = json.dumps(dict(UniqueId='u1', downedGolemBoss=True))
            (folder / 'boss-golem.json').write_text(json.dumps(dict(status='PASS')), 'utf8')
            (folder / 'expected-state').write_text(state, 'utf8')
            (folder / 'verified-checkpoint.json').write_text(state, 'utf8')

            # Reject unsafe names
            for bad in ('', '../escape', 'a/b', 'bad name'):
                with self.assertRaises(ValueError):
                    run.validate_checkpoint_name(bad, worlds_dir=worlds)

            # Successful verified export
            res = run.promote_checkpoint_world(folder, 'src', 'master-post-golem', [dict(id='boss-golem')], worlds_dir=worlds)
            self.assertTrue(res['verified'])
            self.assertEqual((worlds / 'master-post-golem.wld').read_bytes(), b'world-bytes-v1')
            self.assertEqual((worlds / 'master-post-golem.twld').read_bytes(), b'twld-bytes-v1')

            # Refuse overwriting existing archive
            with self.assertRaises(ValueError):
                run.validate_checkpoint_name('master-post-golem', worlds_dir=worlds)

            # Reject mismatched reload verification
            (folder / 'verified-checkpoint.json').write_text(json.dumps(dict(UniqueId='u1', downedGolemBoss=False)), 'utf8')
            bad_res = run.promote_checkpoint_world(folder, 'src', 'master-post-golem-2', [dict(id='boss-golem')], worlds_dir=worlds)
            self.assertFalse(bad_res['verified'])
            self.assertFalse((worlds / 'master-post-golem-2.wld').exists())

    def test_replay_embeds_arena_bounds_and_semantic_hurt_metadata(self):
        with tempfile.TemporaryDirectory() as tmp:
            folder = Path(tmp)
            events = [
                dict(id='boss-golem', tick=10, time='2027-01-02T00:00:00Z', kind='arena',
                     data=dict(bounds=dict(kind='cavern', originX=200, originY=200, leftX=150, rightX=250, topY=156, bottomY=219, enclosed=True, platforms=[190, 200, 210]))),
                dict(id='boss-golem', tick=20, time='2027-01-02T00:00:01Z', kind='boss-state',
                     data=dict(x=200.0, y=170.0, vx=8.0, vy=0.0, targetX=210.0, targetY=200.0, hp=500, e1=30000, wing=150.0, wingMax=170.0, ground=False, L=False, R=True, J=True, D=True, phase='p1')),
                dict(id='boss-golem', tick=30, time='2027-01-02T00:00:02Z', kind='boss-hurt',
                     data=dict(x=205.0, y=170.0, vx=7.5, vy=1.0, damage=60, npc=12, npcType=247, npcName='GolemFistLeft', projectile=0, phase='p1', wing=130.0, L=False, R=True, J=False, D=False)),
            ]
            (folder / 'events.jsonl').write_text('\n'.join(map(json.dumps, events)) + '\n', 'utf8')
            run.replay(folder, 'boss-golem')
            html = (folder / 'replay-boss-golem.html').read_text('utf8')
            self.assertIn('"enclosed": true', html)
            self.assertIn('GolemFistLeft(247)', html)
            self.assertIn('"R J D"', html)


if __name__ == '__main__':
    unittest.main()
