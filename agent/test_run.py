"""Offline checks for sequential actions, cancellation and factual feedback."""
import copy
import json
import os
from pathlib import Path
import tempfile
import threading
import time
from types import SimpleNamespace
import unittest
from unittest.mock import patch

import run as agent


class FakeGame:
    def __init__(self):
        self.state = dict(agentMode='multiplayer_server', gameMenu=False, netMode=2, paused=False, focused=None,
                          worldSession='world-1', tick=100, stopRevision=0,
                          player=None, controllerToken='connection-1', hostSession='host-1', goalId='g1',
                          actor=dict(slot=1, generation=1, active=True, x=100, y=100, life=100, dead=False,
                          deathCount=0, respawnCount=0, moveTicks=0, jumpTicks=0, attackTicks=0,
                          itemAnimation=0, item=3507, combatEvents=[]))
        self.commands = []
        self.blocked = self.reject = self.cancel = False
        self.hold_active = False

    def request(self, command, expected_revision=None, context=None):
        if expected_revision is not None and expected_revision != self.state['stopRevision']:
            raise agent.TaskInterrupted('stale task')
        actor = self.state['actor']
        if command == 'status':
            self.state['tick'] += 6
            if self.cancel:
                self.state['stopRevision'] += 1
            for key in ('moveTicks', 'jumpTicks', 'attackTicks', 'itemAnimation'):
                if actor is None:
                    break
                if self.hold_active:
                    continue
                if key == 'moveTicks' and actor[key] and not self.blocked:
                    actor['x'] += 6
                actor[key] = max(0, actor[key] - 6)
        else:
            self.commands.append((command, copy.deepcopy(self.state)))
            if actor is not None and command.startswith('/tpa right') and not self.reject:
                actor['moveTicks'] = 30
            if actor is not None and command.startswith('/tpa attack') and not self.reject:
                actor['attackTicks'] = 18
            if command == '/tpa stop':
                self.hold_active = False
                if actor is not None:
                    actor['moveTicks'] = actor['attackTicks'] = 0
        return dict(ok=True, accepted=not self.reject, reply='test', state=copy.deepcopy(self.state))


class ActionTests(unittest.TestCase):
    def setUp(self):
        self.game = FakeGame()
        self.control = agent.TaskControl(copy.deepcopy(self.game.state))
        self.requests = patch.object(agent, 'game_request', self.game.request)
        self.requests.start()
        self.addCleanup(self.requests.stop)

    def execute(self, commands):
        with patch.object(agent.time, 'sleep'):
            return agent.execute_actions(commands, 0, self.control)

    def test_blocked_move_reports_failure(self):
        self.game.blocked = True
        result = self.execute(['/tpa right 0.5'])
        self.assertEqual(result['actions'][0]['status'], 'blocked')
        self.assertEqual(len(self.game.commands), 1)

    def test_rejected_command_reports_rejection(self):
        self.game.reject = True
        result = self.execute(['/tpa right'])
        self.assertEqual(result['actions'][0]['status'], 'rejected')
        self.assertEqual(len(self.game.commands), 1)

    def test_partial_movement_followed_by_block_is_not_success(self):
        original = self.game.request

        def request(command, expected_revision=None, context=None):
            if command == 'status' and self.game.state['actor']['moveTicks'] > 0:
                self.game.state['actor'].update(x=110, moveTicks=0,
                                               blockedReason='no_progress_after_jump_attempts')
            return original(command, expected_revision)

        with patch.object(agent, 'game_request', request):
            result = self.execute(['/tpa right 1'])
        self.assertEqual(result['actions'][0]['status'], 'blocked')
        self.assertGreater(result['actions'][0]['deltaX'], 2)
        self.assertEqual(len(self.game.commands), 1)

    def test_local_defense_animation_does_not_extend_model_wait(self):
        original = self.game.request

        def request(command, expected_revision=None, context=None):
            reply = original(command, expected_revision, context)
            if command == 'status' and self.game.commands:
                actor = reply['state']['actor']
                actor.update(x=106, moveTicks=0, itemAnimation=20)
                reply['state'].update(modelInputActive=False, inputOwner='defense')
            return reply

        with patch.object(agent, 'game_request', request):
            result = self.execute(['/tpa right 0.1'])
        self.assertEqual(result['actions'][0]['status'], 'completed')
        self.assertEqual(result['state']['inputOwner'], 'defense')
        self.assertEqual(result['state']['actor']['itemAnimation'], 20)

    def test_survival_preemption_does_not_report_partial_motion_as_complete(self):
        original = self.game.request

        def request(command, expected_revision=None, context=None):
            reply = original(command, expected_revision, context)
            if command == 'status' and self.game.commands:
                reply['state']['actor'].update(x=106, moveTicks=0, itemAnimation=20)
                reply['state'].update(modelInputActive=False, modelActionInterrupted=True, inputOwner='survival')
            return reply

        with patch.object(agent, 'game_request', request):
            result = self.execute(['/tpa right 0.5', '/tpa left 0.5'])
        self.assertFalse(result['ok'])
        self.assertEqual(result['actions'][0]['status'], 'blocked')
        self.assertEqual(len(self.game.commands), 1)

    def test_stop_during_movement_preserves_partial_result(self):
        original = self.game.request

        def request(command, expected_revision=None, context=None):
            reply = original(command, expected_revision)
            if command.startswith('/tpa right'):
                self.game.cancel = True
            return reply

        with patch.object(agent, 'game_request', request):
            result = self.execute(['/tpa right 0.5'])
        self.assertEqual(result['outcome'], 'interrupted')
        self.assertEqual(result['actions'][0]['status'], 'interrupted')
        self.assertEqual(len(self.game.commands), 1)

    def test_stop_between_observation_and_dispatch_rejects_stale_action(self):
        original = self.game.request

        def request(command, expected_revision=None, context=None):
            if command.startswith('/tpa right'):
                self.game.state['stopRevision'] += 1
            return original(command, expected_revision)

        with patch.object(agent, 'game_request', request):
            result = self.execute(['/tpa right'])
        self.assertEqual(result['outcome'], 'interrupted')
        self.assertEqual(self.game.commands, [])

    def test_stop_during_api_wait_does_not_wait_for_response(self):
        release = threading.Event()
        self.game.cancel = True
        try:
            with patch.object(agent, 'chat', side_effect=lambda *a: release.wait(3)):
                started = time.monotonic()
                with self.assertRaises(agent.TaskInterrupted):
                    agent.chat_interruptibly([], self.control)
                self.assertLess(time.monotonic() - started, 1)
        finally:
            release.set()
        self.assertEqual(self.game.commands, [])

    def test_death_interrupts_instead_of_counting_respawn_as_movement(self):
        original = self.game.request

        def request(command, expected_revision=None, context=None):
            reply = original(command, expected_revision)
            if command.startswith('/tpa right'):
                self.game.state['actor'].update(dead=True, deathCount=1, x=10000)
            return reply

        with patch.object(agent, 'game_request', request):
            result = self.execute(['/tpa right'])
        self.assertEqual(result['outcome'], 'interrupted')
        self.assertEqual(len(self.game.commands), 1)


class InterruptionTests(unittest.TestCase):
    """Suspension, unreachable bridge and lost replies must not look like ordinary failures."""

    def setUp(self):
        self.game = FakeGame()
        self.control = agent.TaskControl(copy.deepcopy(self.game.state))
        self.requests = patch.object(agent, 'game_request', self.game.request)
        self.requests.start()
        self.addCleanup(self.requests.stop)

    def execute(self, commands):
        with patch.object(agent.time, 'sleep'):
            return agent.execute_actions(commands, 0, self.control)

    def test_paused_game_is_reported_as_paused_not_generic_unknown(self):
        self.game.state['paused'] = True
        with patch.object(agent, 'RESUME_TIMEOUT', 0.2):
            result = self.execute(['/tpa right 0.5'])
        self.assertEqual(result['outcome'], 'unknown')
        self.assertEqual(result['interruption'], 'paused')
        self.assertFalse(result['resume']['resumed'])
        self.assertEqual(result['actions'], [])
        self.assertEqual(self.game.commands, [])

    def test_frozen_tick_is_reported_separately_from_pause(self):
        original = self.game.request

        def frozen(command, expected_revision=None, context=None):
            actor = self.game.state['actor']
            ticks = (actor['moveTicks'], actor['jumpTicks'], actor['attackTicks'])
            reply = original(command, expected_revision)
            if command == 'status':
                self.game.state['tick'] = 100
                reply['state']['tick'] = 100
                actor.update(moveTicks=ticks[0], jumpTicks=ticks[1], attackTicks=ticks[2])
                reply['state']['actor'].update(moveTicks=ticks[0], jumpTicks=ticks[1], attackTicks=ticks[2])
            return reply

        with patch.object(agent, 'game_request', frozen), \
                patch.object(agent, 'TICK_STALL_SECONDS', 0.05), \
                patch.object(agent, 'RESUME_TIMEOUT', 0.15):
            result = self.execute(['/tpa right 0.5'])
        self.assertEqual(result['interruption'], 'tick_stalled')
        self.assertEqual(result['actions'][0]['status'], 'unknown')


    def _suspend_then(self, change):
        original = self.game.request
        calls = [0]

        def wrapper(command, expected_revision=None, context=None):
            if command.startswith('/tpa right'):
                self.game.state['paused'] = True
                self.game.hold_active = True
            reply = original(command, expected_revision)
            if command == 'status':
                calls[0] += 1
                if calls[0] == 3:
                    self.game.state['paused'] = False
                    change()
            return reply

        with patch.object(agent, 'game_request', wrapper), patch.object(agent, 'RESUME_TIMEOUT', 0.5):
            return self.execute(['/tpa right 2'])

    def test_resume_takes_over_an_action_that_is_still_running(self):
        result = self._suspend_then(lambda: None)
        self.assertEqual(result['interruption'], 'paused')
        self.assertTrue(result['resume']['resumed'])
        self.assertTrue(result['resume']['takeover'])
        self.assertEqual([c[0] for c in self.game.commands], ['/tpa right 2', '/tpa stop'])
        self.assertEqual(self.control.revision, 0)

    def test_changed_identity_during_suspension_never_restores_old_action(self):
        cases = (
            ("stop", lambda state: state.update(stopRevision=1)),
            ("exit", lambda state: state.update(gameMenu=True)),
            ("world", lambda state: state.update(worldSession="world-2")),
            ("actor", lambda state: state["actor"].update(generation=2)),
        )
        for label, change in cases:
            with self.subTest(case=label):
                self.game = FakeGame()
                self.control = agent.TaskControl(copy.deepcopy(self.game.state))
                result = self._suspend_then(lambda: change(self.game.state))
                self.assertEqual(result["outcome"], "interrupted")
                self.assertEqual(result["interruption"], "cancelled")
                self.assertEqual([command for command, _ in self.game.commands], ["/tpa right 2"])

    def test_resume_records_advanced_navigation_sequence_without_claiming_success(self):
        nav = dict(active=True, sequence=1, status='running', targetX=200)
        self.game.state['actor']['navigation'] = nav
        result = self._suspend_then(
            lambda: self.game.state['actor'].update(navigation=dict(nav, active=False, sequence=2, status='arrived')))
        evidence = result['evidence']['navigation']
        self.assertEqual((evidence['before'], evidence['after'], evidence['advanced']), (1, 2, True))
        self.assertEqual(result['actions'][0]['status'], 'unknown')

    def test_resume_records_unchanged_sequence_as_not_advanced(self):
        nav = dict(active=True, sequence=1, status='running', targetX=200)
        self.game.state['actor']['navigation'] = nav
        result = self._suspend_then(
            lambda: self.game.state['actor'].update(navigation=dict(nav, active=False)))
        evidence = result['evidence']['navigation']
        self.assertEqual((evidence['before'], evidence['after'], evidence['advanced']), (1, 1, False))
        self.assertEqual(result['actions'][0]['status'], 'unknown')

    def test_report_keeps_action_interruption_details(self):
        report = {}
        args = SimpleNamespace(stop=False, check_api=False, goal='Walk', max_turns=2)

        def chat(messages, tools=None):
            self.game.state['paused'] = True
            return {"choices": [{"message": {"role": "assistant", "content": "", "tool_calls": [
                {"id": "c1", "function": {"name": "game_actions",
                                          "arguments": json.dumps({"commands": ["/tpa right 1"]})}}]}}]}

        with patch.object(agent, 'chat', side_effect=chat), patch.object(agent, 'RESUME_TIMEOUT', 0.2):
            expected = {**agent.multiplayer_identity(self.game.state), 'stopRevision': self.game.state['stopRevision']}
            agent.run(args, report, expected)
        self.assertEqual(report['outcome'], 'unknown')
        self.assertEqual(report['interruption'], 'paused')
        self.assertFalse(report['resume']['resumed'])

    def test_unconfirmed_stop_is_reported_instead_of_silently_dropped(self):
        report = {}
        args = SimpleNamespace(stop=False, check_api=False, goal='Walk', max_turns=2)
        original = self.game.request

        def no_stop(command, expected_revision=None, context=None):
            if command == '/tpa stop':
                raise agent.Unreachable('stop not answered', executed=False)
            return original(command, expected_revision)

        with patch.object(agent, 'game_request', no_stop), \
                patch.object(agent, 'chat_interruptibly', side_effect=agent.TaskInterrupted('user stop')), \
                patch.object(agent, 'RESUME_TIMEOUT', 0.2):
            expected = {**agent.multiplayer_identity(self.game.state), 'stopRevision': self.game.state['stopRevision']}
            agent.run(args, report, expected)
        self.assertEqual(report['outcome'], 'interrupted')
        self.assertIn('stop_error', report)


def server_state(**overrides):
    state = dict(agentMode="multiplayer_server", netMode=2, gameMenu=False, paused=False,
                 focused=None, worldSession="world-1", tick=500, stopRevision=3, player=None,
                 actor=dict(slot=200, generation=2, active=True, x=100.0, y=100.0,
                            velocityX=0.0, velocityY=0.0, life=100, dead=False,
                            deathCount=0, respawnCount=0, combatEvents=[]))
    state.update(overrides)
    return state


class StructuredSkillTests(unittest.TestCase):
    def pickup(self, drops, lose_reply=False, **metadata):
        state = server_state(goalId="pickup-goal", hostSession="lease", controllerToken="controller",
                             pickupItemType=9, skillProtocol=1)
        commands = []
        submitted = []

        def request(command, revision=None, context=None):
            commands.append(command)
            if command == "status":
                return {"state": state}
            self.assertEqual(revision, state["stopRevision"])
            self.assertEqual(context["version"], 1)
            self.assertEqual(context["hostSession"], "lease")
            if command == "skill-list":
                return {"accepted": True, "version": 1, "authorization": {"pickupItemType": 9}, "skills": [
                    {"id": "query_nearby_items", "allowed": True, "mode": "read"},
                    {"id": "pickup_item", "allowed": True, "mode": "continuous"},
                    {"id": "craft_item", "allowed": False, "mode": "transaction"},
                ]}
            if command == "skill-call" and context["skill"] == "query_nearby_items":
                return {"accepted": True, "data": {"items": drops, **metadata}}
            if command == "skill-call" and context["skill"] == "pickup_item":
                submitted.append(context["arguments"]["target_id"])
                if lose_reply:
                    raise agent.OutcomeUnknown("lost start reply")
                return {"accepted": True, "taskId": "pickup-goal",
                        "task": {"id": "pickup-goal", "kind": "pickup", "status": "accepted"}}
            self.assertEqual(command, "skill-status")
            self.assertEqual(context["task_id"], "pickup-goal")
            return {"accepted": True, "taskId": "pickup-goal",
                    "task": {"id": "pickup-goal", "kind": "pickup", "status": "succeeded",
                             "committed": True, "description": "已确认入包 3 个木材。",
                             "evidence": {"item": 9, "received": 3}}}

        def model(messages, tools):
            self.assertEqual([tool["function"]["name"] for tool in tools], ["game_skill"])
            self.assertEqual(tools[0]["function"]["parameters"]["properties"]["skill"]["enum"],
                             ["query_nearby_items", "pickup_item"])
            prior = next((json.loads(msg["content"]) for msg in messages if msg["role"] == "tool"), None)
            if prior is None:
                arguments = {"skill": "query_nearby_items", "arguments": {}}
            else:
                item = next((item for item in prior["data"]["items"]
                             if item["matchesAuthorization"] and item["spaceAvailable"]), None)
                if item is None:
                    return {"choices": [{"message": {"role": "assistant", "content": "已拾取木材。"}}]}
                arguments = {"skill": "pickup_item", "arguments": {"target_id": item["target_id"]}}
            return {"choices": [{"message": {"role": "assistant", "tool_calls": [
                {"id": "tool", "function": {"name": "game_skill", "arguments": json.dumps(arguments)}}
            ]}}]}

        report = {}
        expected = {**agent.multiplayer_identity(state), "stopRevision": 3}
        with (patch.object(agent, "game_request", side_effect=request),
              patch.object(agent, "chat", side_effect=model), patch.object(agent.time, "sleep")):
            agent.run(SimpleNamespace(check_api=False, goal="让模型拾取木材", max_turns=3), report, expected)
        return report, commands, submitted

    def test_model_selects_matching_observed_drop_and_waits_for_server_result(self):
        report, commands, submitted = self.pickup([
            {"target_id": "gel", "type": 23, "matchesAuthorization": False, "spaceAvailable": True},
            {"target_id": "wood", "type": 9, "matchesAuthorization": True, "spaceAvailable": True},
        ])
        self.assertEqual(submitted, ["wood"])
        self.assertEqual(report["outcome"], "goal_succeeded")
        self.assertEqual(report["skill"]["evidence"]["received"], 3)
        self.assertIn("skill-status", commands)

    def test_missing_drop_finishes_after_the_server_observation(self):
        report, _, submitted = self.pickup([
            {"target_id": "gel", "type": 23, "matchesAuthorization": False, "spaceAvailable": True},
        ], hasAuthorizedDrop=False, requestedItemName="木材")
        self.assertEqual(submitted, [])
        self.assertEqual(report["outcome"], "failed")
        self.assertEqual(report["reasonCode"], "no_target")
        self.assertEqual(report["summary"], "附近没有找到掉落的木材。")
        self.assertEqual(len(report["turns"]), 1)

    def test_empty_legacy_observation_can_also_confirm_no_target(self):
        report, _, submitted = self.pickup([])
        self.assertEqual(submitted, [])
        self.assertEqual(report["outcome"], "failed")
        self.assertEqual(report["reasonCode"], "no_target")

    def test_authorized_drop_filtered_out_of_list_does_not_become_no_target(self):
        report, _, submitted = self.pickup([
            {"target_id": "gel", "type": 23, "matchesAuthorization": False, "spaceAvailable": True},
        ] * 12, hasAuthorizedDrop=True)
        self.assertEqual(submitted, [])
        self.assertEqual(report["outcome"], "task_unconfirmed")
        self.assertNotIn("reasonCode", report)

    def test_full_inventory_does_not_become_no_target(self):
        report, _, submitted = self.pickup([
            {"target_id": "wood", "type": 9, "matchesAuthorization": True, "spaceAvailable": False},
        ], hasAuthorizedDrop=True)
        self.assertEqual(submitted, [])
        self.assertEqual(report["outcome"], "task_unconfirmed")
        self.assertIn("背包没有空间", report["summary"])

    def test_lost_start_reply_checks_receipt_without_replaying_write(self):
        report, commands, submitted = self.pickup([
            {"target_id": "wood", "type": 9, "matchesAuthorization": True, "spaceAvailable": True},
        ], lose_reply=True)
        self.assertEqual(submitted, ["wood"])
        self.assertEqual(commands.count("skill-status"), 1)
        self.assertEqual(report["outcome"], "goal_succeeded")

    def test_lost_craft_reply_can_confirm_the_receipt_after_goal_replacement(self):
        calls = []
        control = agent.TaskControl(server_state(goalId="craft", hostSession="lease", controllerToken="controller"))
        control.skills = {"craft_item": {"mode": "transaction"}}

        def request(command, revision, context):
            calls.append(command)
            if command == "skill-call":
                raise agent.OutcomeUnknown("lost commit reply")
            if command == "skill-status":
                return {"accepted": True, "taskId": "craft", "task": {"itemType": 24, "completed": True,
                        "output": {"itemType": 24, "quantity": 1}, "message": "已确认实际制作。"}}
            raise AssertionError("The committed receipt is enough even when the original goal is closed.")

        with patch.object(control, "request", side_effect=request):
            result = agent.execute_game_skill({"skill": "craft_item", "arguments": {"item_id": 24, "quantity": 1}},
                                              control, ("recipe-craft", 24, 1))
        self.assertEqual(calls, ["skill-call", "skill-status"])
        self.assertEqual(result["terminal"], "goal_succeeded")

    def test_model_craft_waits_for_server_station_approach(self):
        state = server_state(goalId="craft", hostSession="lease", controllerToken="controller")
        control = agent.TaskControl(state)
        control.skills = {"craft_item": {"mode": "transaction"}}
        pending = {"itemType": 24, "code": "approaching_station", "completed": False}
        result = {"itemType": 24, "code": "crafted", "completed": True,
                  "output": {"itemType": 24, "quantity": 1}}
        with patch.object(control, "request", side_effect=[
            {"accepted": True, "skill": pending},
            {"accepted": True, "taskId": "craft", "task": pending},
            {"accepted": True, "taskId": "craft", "task": result},
        ]) as requests, patch.object(agent.time, "sleep"):
            reply = agent.execute_game_skill({"skill": "craft_item", "arguments": {"item_id": 24, "quantity": 1}},
                                             control, ("recipe-craft", 24, 1))
        self.assertEqual([call.args[0] for call in requests.call_args_list], ["skill-call", "skill-status", "skill-status"])
        self.assertEqual(reply["terminal"], "goal_succeeded")

    def test_legacy_model_craft_reports_terminal_message_after_station_approach(self):
        state = server_state(goalId="craft", hostSession="lease", controllerToken="controller")
        control = agent.TaskControl(state)
        pending = {"itemType": 24, "code": "approaching_station", "completed": False}
        crafted = {"itemType": 24, "code": "crafted", "completed": True,
                   "output": {"itemType": 24, "quantity": 1}, "message": "已制作木剑。"}
        with patch.object(control, "request", side_effect=[
            {"state": state},
            {"accepted": True, "state": state, "skill": pending, "reply": "正在前往工作台。"},
            {"accepted": True, "taskId": "craft", "task": crafted},
        ]) as requests, patch.object(agent.time, "sleep"):
            result = agent.execute_actions([agent.WOODEN_SWORD_CRAFT], 0, control)
        self.assertEqual([call.args[0] for call in requests.call_args_list],
                         ["status", agent.WOODEN_SWORD_CRAFT, "skill-status"])
        self.assertTrue(result["ok"])
        self.assertEqual(result["actions"][0]["reply"], "已制作木剑。")


class ToolBatchTests(unittest.TestCase):
    @staticmethod
    def tool(name, arguments, call_id=None):
        return {"id": call_id or arguments.get("skill") or name,
                "function": {"name": name, "arguments": json.dumps(arguments)}}

    def run_batch(self, calls, recipe_action="recipe-craft 24 1"):
        state = server_state(goalId="craft", hostSession="host", controllerToken="owner", skillProtocol=1,
                             recipeAction=recipe_action)
        executed = []

        def request(command, revision=None, context=None):
            if command in ("status", "/tpa stop"):
                return {"state": state}
            if command == "skill-list":
                return {"accepted": True, "version": 1, "authorization": {}, "skills": [
                    {"id": "query_recipe", "mode": "read", "allowed": True},
                    {"id": "query_inventory", "mode": "read", "allowed": True},
                    {"id": "craft_item", "mode": "transaction", "allowed": True},
                ]}
            self.assertEqual(command, "skill-call")
            skill = context["skill"]
            executed.append(skill)
            if skill == "query_inventory":
                return {"accepted": True, "data": [{"type": 9, "usable": 7}]}
            if skill == "query_recipe":
                return {"accepted": True, "skill": {"itemType": 24, "completed": True}, "reply": "配方已查询。"}
            self.assertEqual(skill, "craft_item")
            return {"accepted": True, "skill": {"itemType": 24, "completed": True,
                                               "output": {"itemType": 24, "quantity": 1}}}

        report = {}
        expected = {**agent.multiplayer_identity(state), "stopRevision": 3}
        with (patch.object(agent, "game_request", side_effect=request),
              patch.object(agent, "chat", return_value={"choices": [{"message": {"tool_calls": calls}}]})):
            agent.run(SimpleNamespace(check_api=False, goal="检查木剑制作", max_turns=1), report, expected)
        return report, executed

    def test_recipe_and_inventory_run_before_a_single_write(self):
        report, executed = self.run_batch([
            self.tool("game_skill", {"skill": "craft_item", "arguments": {"item_id": 24, "quantity": 1}}),
            self.tool("game_skill", {"skill": "query_recipe", "arguments": {"item_id": 24}}),
            self.tool("game_skill", {"skill": "query_inventory", "arguments": {}}),
        ])
        self.assertEqual(executed, ["query_recipe", "query_inventory", "craft_item"])
        self.assertEqual(report["outcome"], "goal_succeeded")
        self.assertEqual(len(report["turns"][0]["tools"]), 3)

    def test_two_possible_writes_are_denied_without_discarding_inventory(self):
        report, executed = self.run_batch([
            self.tool("game_skill", {"skill": "craft_item", "arguments": {"item_id": 24, "quantity": 1}}),
            self.tool("game_actions", {"commands": [agent.WOODEN_SWORD_CRAFT]}),
            self.tool("game_skill", {"skill": "query_inventory", "arguments": {}}),
        ])
        self.assertEqual(executed, ["query_inventory"])
        results = {tool["call_id"]: tool["result"] for tool in report["turns"][0]["tools"]}
        self.assertTrue(results["query_inventory"]["accepted"])
        self.assertIn("均未执行", results["craft_item"]["error"])
        self.assertIn("均未执行", results["game_actions"]["error"])

    def test_terminal_recipe_query_finishes_remaining_reads_and_skips_write(self):
        report, executed = self.run_batch([
            self.tool("game_skill", {"skill": "query_recipe", "arguments": {"item_id": 24}}),
            self.tool("game_skill", {"skill": "query_inventory", "arguments": {}}),
            self.tool("game_skill", {"skill": "craft_item", "arguments": {"item_id": 24, "quantity": 1}}),
        ], recipe_action="recipe-query 24")
        self.assertEqual(executed, ["query_recipe", "query_inventory"])
        self.assertEqual(report["outcome"], "goal_succeeded")
        self.assertIn("目标终态", report["turns"][0]["tools"][-1]["result"]["error"])


class PlanHostTests(unittest.TestCase):
    def drive_craft(self, wood, lose_submission=False, lose_receipt=False):
        model_state = server_state(goalId="goal", hostSession="host", controllerToken="owner", skillProtocol=1,
                                   planAuthorization={"kind": "craft", "itemId": 24, "quantity": 1, "woodBudget": 7})
        plan = {"id": "plan", "goalId": "goal", "status": "planning", "version": 0, "observationTick": 500}
        proposals = []

        def request(command, revision=None, context=None):
            if command == "status":
                return {"state": model_state}
            self.assertEqual(context["controllerToken"], "owner")
            if command == "skill-list":
                return {"accepted": True, "version": 1, "authorization": {},
                        "skills": [{"id": "query_inventory", "mode": "read", "allowed": True},
                                   {"id": "query_recipe", "mode": "read", "allowed": True},
                                   {"id": "collect_wood", "allowed": False, "planAllowed": True},
                                   {"id": "craft_item", "allowed": False, "planAllowed": True}]}
            if command == "skill-call":
                if context["skill"] == "query_recipe":
                    self.assertEqual(context["arguments"], {"item_id": 24})
                    return {"accepted": True, "skill": {"itemType": 24, "recipes": []}}
                self.assertEqual(context["skill"], "query_inventory")
                return {"accepted": True, "data": [{"type": 9, "usable": wood}]}
            if command == "plan-submit":
                self.assertEqual(context["expected_version"], 0)
                self.assertEqual(context["observation_tick"], 500)
                proposals.append(context["steps"])
                if not lose_receipt:
                    plan.update(version=1, status="succeeded", submissionId=context["submission_id"],
                                description="成品已经确认。", receipts=[{"committed": True}])
                if lose_submission:
                    raise agent.OutcomeUnknown("lost plan acknowledgement")
                return {"accepted": True, "plan": dict(plan)}
            self.assertEqual(command, "plan-status")
            return {"accepted": True, "plan": dict(plan)}

        def model(messages, tools):
            self.assertEqual([tool["function"]["name"] for tool in tools], ["game_skill", "submit_plan"])
            results = {m["tool_call_id"]: json.loads(m["content"]) for m in messages if m["role"] == "tool"}
            if not results:
                calls = [
                    ToolBatchTests.tool("game_skill", {"skill": "query_recipe", "arguments": {"item_id": 24}}),
                    ToolBatchTests.tool("game_skill", {"skill": "query_inventory", "arguments": {}}),
                ]
            else:
                self.assertTrue(results["query_recipe"]["accepted"])
                missing = 7 - results["query_inventory"]["data"][0]["usable"]
                steps = ([{"skill": "collect_wood", "arguments": {"quantity": missing}}] if missing > 0 else [])
                steps.append({"skill": "craft_item", "arguments": {"item_id": 24, "quantity": 1}})
                calls = [ToolBatchTests.tool("submit_plan", {"steps": steps})]
            return {"choices": [{"message": {"role": "assistant", "tool_calls": calls}}]}

        report = {}
        expected = {**agent.multiplayer_identity(model_state), "stopRevision": 3}
        with (patch.object(agent, "game_request", side_effect=request),
              patch.object(agent, "chat", side_effect=model), patch.object(agent.time, "sleep")):
            agent.run(SimpleNamespace(check_api=False, goal="plan craft 24 1 7", max_turns=5), report, expected)
        return report, proposals

    def test_model_uses_actual_inventory_to_choose_different_plans(self):
        full, full_proposals = self.drive_craft(7)
        deficit, deficit_proposals = self.drive_craft(3)
        self.assertEqual((full["outcome"], deficit["outcome"]), ("goal_succeeded", "goal_succeeded"))
        self.assertEqual([step["skill"] for step in full_proposals[0]], ["craft_item"])
        self.assertEqual(deficit_proposals[0][0]["arguments"], {"quantity": 4})

    def test_lost_plan_response_reconciles_without_resubmission(self):
        report, proposals = self.drive_craft(3, lose_submission=True)
        self.assertEqual(report["outcome"], "goal_succeeded")
        self.assertEqual(len(proposals), 1)

    def test_no_matching_plan_receipt_leaves_the_write_unknown(self):
        report, proposals = self.drive_craft(3, lose_submission=True, lose_receipt=True)
        self.assertEqual(report["outcome"], "unknown")
        self.assertEqual(len(proposals), 1)


class AgentModeTests(unittest.TestCase):
    """Batch 1: the probe must only trust snapshots from the configured game role."""

    def test_accepts_server_snapshot(self):
        agent.validate_snapshot(agent.observation({"state": server_state(), "ok": True, "accepted": True, "reply": "Snapshot"}), "multiplayer_server")

    def test_rejects_client_snapshot_for_server_mode(self):
        with self.assertRaises(RuntimeError):
            agent.validate_snapshot(agent.observation({"state": server_state(netMode=1), "ok": True, "accepted": True, "reply": "Snapshot"}), "multiplayer_server")

    def test_rejects_mode_value_mismatch(self):
        with self.assertRaises(RuntimeError):
            agent.validate_snapshot(agent.observation({"state": server_state(agentMode=None), "ok": True, "accepted": True, "reply": "Snapshot"}), "multiplayer_server")
        with self.assertRaises(RuntimeError):
            agent.validate_snapshot(agent.observation({"state": server_state(netMode=0), "ok": True, "accepted": True, "reply": "Snapshot"}), "multiplayer_server")

    def test_rejects_human_player_in_server_snapshot(self):
        with self.assertRaises(RuntimeError):
            agent.validate_snapshot(agent.observation({"state": server_state(player={"slot": 1}), "ok": True, "accepted": True, "reply": "Snapshot"}), "multiplayer_server")

    def test_rejects_server_snapshot_without_generation(self):
        state = server_state()
        del state["actor"]["generation"]
        with self.assertRaises(RuntimeError):
            agent.validate_snapshot(agent.observation({"state": state, "ok": True, "accepted": True, "reply": "Snapshot"}), "multiplayer_server")

    def test_probe_sends_only_status_and_never_reads_goals(self):
        calls = []

        def request(command, expected_revision=None, context=None):
            calls.append(command)
            self.assertEqual(context["agentMode"], "multiplayer_server")
            return {"ok": True, "accepted": True, "reply": "Snapshot", "state": server_state()}

        report = {}
        with patch.object(agent, "game_request", side_effect=request), \
                patch.object(agent, "chat", side_effect=AssertionError("probe called the model")):
            agent.probe(SimpleNamespace(agent_mode="multiplayer_server"), report)
        self.assertEqual(calls, ["status"])
        self.assertEqual(report["outcome"], "probe_ok")
        self.assertEqual(report["state"]["actor"]["generation"], 2)

    def test_probe_argument_conflicts(self):
        base = dict(host=False, goal=None, stop=False, check_api=False, max_goals=0,
                    goal_file=None,
                    agent_mode="multiplayer_server", probe=True)
        self.assertEqual(agent.probe_conflicts(SimpleNamespace(**base)), [])
        for name, value in (("host", True), ("goal", "walk"), ("stop", True),
                            ("check_api", True), ("max_goals", 2)):
            args = SimpleNamespace(**{**base, name: value})
            self.assertIn("--" + name.replace("_", "-"), agent.probe_conflicts(args))
        args = SimpleNamespace(**{**base, "goal_file": "other.md"})
        self.assertIn("--goal-file", agent.probe_conflicts(args))

    def test_multiplayer_mode_requires_probe(self):
        args = SimpleNamespace(agent_mode="multiplayer_server", probe=False)
        self.assertIsNotNone(agent.mode_usage_error(args))
        args.probe = True
        self.assertIsNone(agent.mode_usage_error(args))

    def test_bridge_directory_is_absolute(self):
        self.assertTrue(agent.BRIDGE_DIR.is_absolute())

    def test_retired_single_player_transport_rejects_before_io(self):
        with patch.object(agent, 'pipe_exchange') as exchange:
            with self.assertRaisesRegex(RuntimeError, 'single-player Agent bridge has been retired'):
                agent.game_request('status')
        exchange.assert_not_called()


class MultiplayerHostTests(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory(dir=os.environ.get('TPA_TEST_MAILBOX'))
        self.addCleanup(directory.cleanup)
        reports = patch.object(agent, 'REPORT_DIR', Path(directory.name) / 'reports')
        reports.start()
        self.addCleanup(reports.stop)
        self.game = FakeGame()
        self.game.state.update(agentMode='multiplayer_server', netMode=2, player=None,
                               controllerToken='connection-1', hostSession='host-1', goalId='g1')
        self.game.state['actor'].update(generation=1, active=True)
        self.args = SimpleNamespace(agent_mode='multiplayer_server', host_session='host-1', max_turns=2)
        self.pending = None
        self.replies = {}
        self.sent = []
        for name, callback in (('game_request', self.request), ('pipe_exchange', self.pipe_request)):
            patched = patch.object(agent, name, callback)
            patched.start()
            self.addCleanup(patched.stop)

    def pipe_request(self, command, expected_revision=None, context=None):
        if command in ('host-heartbeat', 'host-disconnect'):
            return {'accepted': True}
        if command == 'host-poll':
            return {'accepted': True, 'goal': self.pending}
        if command in ('goal-ack', 'goal-result'):
            envelope = {'id': context['goalId'], 'agentMode': 'multiplayer_server', **context}
            kind = 'ack' if command == 'goal-ack' else 'result'
            suffix = f"-{context['status']}" if kind == 'ack' else ''
            self.replies[f"goal-{kind}-{envelope['id']}{suffix}.json"] = envelope
            if self.pending and self.pending['id'] == context['goalId']:
                self.pending = None
            return {'accepted': True}
        return self.request(command, expected_revision, context)

    def wait_for(self, key):
        return self.replies[key]

    def test_idle_pipe_host_registers_and_disconnects_without_a_model_request(self):
        report = {}
        with patch.object(agent, 'pipe_exchange', wraps=self.pipe_request) as exchange, \
                patch.object(agent, 'chat', side_effect=AssertionError('idle host called the model')):
            agent.host(self.args, report, idle_polls=1)
        self.assertEqual([call.args[0] for call in exchange.call_args_list],
                         ['host-heartbeat', 'host-poll', 'host-disconnect'])
        self.assertEqual(report['goals'], [])

    def test_conversation_returns_text_without_exposing_action_tools(self):
        pending = {'chat': {'id': 'c1', 'text': '我们接下来做什么？'}}
        answer = {'choices': [{'message': {'content': '可以一起准备建房材料。'}}]}
        with patch.object(agent, 'pipe_exchange', side_effect=[pending, {}]) as exchange, \
                patch.object(agent, 'chat', return_value=answer) as model:
            agent.conversation_tick('host')
        prompt = model.call_args.args[0][0]['content']
        self.assertIn('你是玩家在 Terraria 世界里的 AI 队友', prompt)
        self.assertIn('谈共同的据点或行动用「我们」', prompt)
        self.assertEqual(model.call_args.kwargs, {'max_tokens': 160, 'timeout': 12})
        self.assertEqual([call.args[0] for call in exchange.call_args_list], ['chat-poll', 'chat-result'])
        self.assertEqual(exchange.call_args.kwargs['context'],
                         {'hostSession': 'host', 'chatId': 'c1', 'summary': '可以一起准备建房材料。'})

    def test_conversation_model_failure_returns_only_a_chat_result(self):
        pending = {'chat': {'id': 'c2', 'text': '你觉得呢？'}}
        with patch.object(agent, 'pipe_exchange', side_effect=[pending, {}]) as exchange, \
                patch.object(agent, 'chat', side_effect=RuntimeError('offline')):
            agent.conversation_tick('host')
        self.assertEqual([call.args[0] for call in exchange.call_args_list], ['chat-poll', 'chat-result'])
        self.assertEqual(exchange.call_args.kwargs['context']['summary'], '对话模型暂时不可用。')

    def test_conversation_injects_readonly_ambient_context_without_tools(self):
        pending = {'chat': {
            'id': 'c3',
            'text': '外面什么情况？',
            'ambient': {'summary': '夜晚、下雨、血月；位置：地表/森林；生命 80/100，魔力 20/20'},
        }}
        answer = {'choices': [{'message': {'content': '外面下着雨还撞上血月了，赶紧把门堵上吧。'}}]}
        with patch.object(agent, 'pipe_exchange', side_effect=[pending, {}]) as exchange, \
                patch.object(agent, 'chat', return_value=answer) as model:
            agent.conversation_tick('host')
        prompt = model.call_args.args[0][0]['content']
        self.assertIn('当前环境观察（只读实况）', prompt)
        self.assertIn('夜晚、下雨、血月', prompt)
        self.assertNotIn('当前未附带实时环境观察', prompt)
        self.assertNotIn('tools', model.call_args.kwargs)
        self.assertEqual(exchange.call_args.kwargs['context']['summary'], '外面下着雨还撞上血月了，赶紧把门堵上吧。')

    def request(self, command, expected_revision=None, context=None):
        self.assertEqual(context['agentMode'], 'multiplayer_server')
        self.sent.append((command, copy.deepcopy(context)))
        if command != 'status':
            if context != {**agent.multiplayer_identity(self.game.state), 'agentMode': 'multiplayer_server'}:
                raise agent.TaskInterrupted('expired ownership')
        revision = self.game.state['stopRevision']
        result = self.game.request(command, expected_revision)
        if command == '/tpa stop':  # agent cleanup stops input without cancelling its own goal
            self.game.state['stopRevision'] = revision
            result['state']['stopRevision'] = revision
        return result

    def post_goal(self, **overrides):
        goal = dict(id='g1', text='向右走一秒然后停止', agentMode='multiplayer_server', stopRevision=0,
                    worldSession='world-1', actorGeneration=1, controllerToken='connection-1', hostSession='host-1')
        goal.update(overrides)
        self.pending = goal

    def test_retry_untransmitted_ack_does_not_skip_work(self):
        self.post_goal()
        seen = set()
        with patch.object(agent, 'goal_ack', side_effect=agent.Unreachable("before send", executed=False)):
            with self.assertRaises(agent.Unreachable):
                agent.host_tick(self.args, {}, seen)
        self.assertFalse(seen)
        with patch.object(agent, 'run') as execute:
            agent.host_tick(self.args, {}, seen)
        execute.assert_called_once()
        self.assertIn("goal-result-g1.json", self.replies)

    def test_saved_reports_strip_private_connection_fields(self):
        payload = {"turns": [{"state": self.game.state}]}
        path = agent.REPORT_DIR / "privacy.json"
        path.parent.mkdir(exist_ok=True)
        agent._write_json(path, payload)
        data = path.read_text(encoding="utf-8")
        self.assertNotIn("connection-1", data)
        self.assertNotIn("host-1", data)
        self.assertIn("goalId", data)
        self.assertEqual(self.game.state["controllerToken"], "connection-1")

    def test_uncertain_ack_recovers_even_when_poll_is_empty(self):
        self.post_goal()
        def lost(*args):
            self.pending = None
            self.game.state['goalAcknowledged'] = True
            raise agent.OutcomeUnknown("reply lost")
        seen = set()
        with patch.object(agent, 'goal_ack', side_effect=lost) as ack, patch.object(agent, 'run') as execute:
            with self.assertRaises(agent.OutcomeUnknown):
                agent.host_tick(self.args, {}, seen)
            agent.host_tick(self.args, {}, seen)
        ack.assert_called_once()
        execute.assert_called_once()

    def test_refused_ack_does_not_execute(self):
        self.post_goal()
        with patch.object(agent, 'goal_ack', return_value={'accepted': False}), patch.object(agent, 'run') as execute:
            agent.host_tick(self.args, {}, set())
        execute.assert_not_called()

    def test_result_retry_only_resends_receipt(self):
        self.post_goal()
        report = {}
        with patch.object(agent, 'run') as execute, patch.object(agent.time, 'sleep'), patch.object(
                agent, 'goal_result', side_effect=[agent.OutcomeUnknown('lost'), {'recorded': True}]) as send:
            agent.host_tick(self.args, report, set())
        execute.assert_called_once()
        self.assertEqual(send.call_count, 2)
        self.assertTrue(report['goals'][0]['resultConfirmed'])

    def test_timeout_after_craft_uses_existing_commit_without_repeating_write(self):
        self.game.state.update(recipeAction="wooden-sword-craft")
        control = agent.TaskControl(agent.observation({"state": self.game.state}))
        def exchange(command, revision=None):
            if command == "wooden-sword-craft":
                self.game.state["craftResult"] = dict(itemType=24, completed=True, executions=1,
                                                      output=dict(itemType=24, quantity=1), message="已制作")
                raise agent.OutcomeUnknown("reply lost")
            return {"state": self.game.state}
        with patch.object(control, 'request', side_effect=exchange) as mock:
            result = agent.execute_actions(["wooden-sword-craft"], 0, control)
        self.assertTrue(result["ok"])
        self.assertEqual([c.args[0] for c in mock.call_args_list], ["status", "wooden-sword-craft", "status"])

    def test_multiplayer_goal_executes_with_bound_identity(self):
        replies = [
            {'choices': [{'message': {'role': 'assistant', 'content': '', 'tool_calls': [
                {'id': 'c', 'function': {'name': 'game_actions', 'arguments':
                    json.dumps({'commands': ['/tpa right 1'], 'wait_seconds': 0})}}]}}]},
            {'choices': [{'message': {'role': 'assistant', 'content': '已停止'}}]},
        ]
        report = {}
        self.post_goal()
        with patch.object(agent, 'chat', side_effect=replies), patch.object(agent.time, 'sleep'):
            agent.host_tick(self.args, report, set())
        self.assertEqual(report['goals'][0]['status'], 'finished')
        self.assertEqual(report['goals'][0]['actions'][0]['status'], 'completed')
        self.assertGreater(report['goals'][0]['actions'][0]['deltaX'], 0)
        self.assertEqual(self.wait_for('goal-result-g1.json')['agentMode'], 'multiplayer_server')

    def test_failed_combat_goal_reports_the_failure_instead_of_default_summary(self):
        self.prepare_dummy()
        with patch.object(agent, 'chat', side_effect=RuntimeError("模型连接失败")):
            agent.host_tick(self.args, {}, set())
        result = self.wait_for('goal-result-g1.json')
        self.assertEqual(result['status'], 'failed')
        self.assertEqual(result['summary'], '模型连接失败')
        self.assertEqual([command for command, _ in self.sent if command != 'status'], ['/tpa stop'])
        self.assertTrue(all(context.get('goalId') == 'g1' for command, context in self.sent if command == 'status'))

    def test_stale_controller_generation_host_and_world_do_not_call_model(self):
        for change in ({'controllerToken': 'old'}, {'actorGeneration': 0}, {'hostSession': 'old'},
                       {'worldSession': 'old'}, {'stopRevision': -1}, {'id': 'old'}):
            with self.subTest(change=change), patch.object(agent, 'chat', side_effect=AssertionError('stale goal ran')):
                self.post_goal(**change)
                report = {}
                agent.host_tick(self.args, report, set())
                self.assertEqual(report['goals'], [])

    def test_identity_change_while_waiting_for_model_discards_response(self):
        self.post_goal()
        def chat(*args):
            self.game.state['controllerToken'] = 'connection-2'
            return {'choices': [{'message': {'role': 'assistant', 'content': '', 'tool_calls': [
                {'id': 'c', 'function': {'name': 'game_actions', 'arguments':
                    json.dumps({'commands': ['/tpa right 1']})}}]}}]}
        report = {}
        with patch.object(agent, 'chat', side_effect=chat):
            agent.host_tick(self.args, report, set())
        self.assertEqual(report['goals'][0]['status'], 'interrupted')
        self.assertNotIn('/tpa right 1', [c for c, _ in self.sent])

    def test_replacement_old_cleanup_keeps_old_identity(self):
        control = agent.TaskControl(copy.deepcopy(self.game.state))
        self.game.state.update(goalId='g2', stopRevision=1)
        with self.assertRaises(agent.TaskInterrupted):
            control.observe()
        with self.assertRaises(agent.TaskInterrupted):
            control.request('/tpa stop', control.revision)
        self.assertEqual(self.game.state['goalId'], 'g2')
        self.assertEqual(self.sent[-1][1]['goalId'], 'g1')

    def test_ai_rebuild_and_host_restart_interrupt_active_task(self):
        for key in ('actorGeneration', 'hostSession'):
            state = copy.deepcopy(self.game.state)
            control = agent.TaskControl(state)
            if key == 'actorGeneration':
                self.game.state['actor']['generation'] += 1
            else:
                self.game.state['hostSession'] = 'new-host'
            with self.assertRaises(agent.TaskInterrupted):
                control.observe()
            self.game.state = state

    def test_multiplayer_whitelist_allows_only_one_bounded_action(self):
        for command in ('/tpa spawn', '/tpa equip wood', '/tpa attack right 2', '/tpa mine 1 2',
                        '/tpa goto 100', '/tpa right 4', '/tpa right 0', '/tpa jump', '/tpa down', '/tpa select 50',
                        'wooden-sword-craft 2', 'iron-sword-craft', 'recipe-query 40 20',
                        'recipe-craft 40 0', 'recipe-craft 40 201', 'recipe-craft 0',
                        'collect-wood 0', 'collect-wood 201', 'collect-wood 10 stone'):
            with self.subTest(command=command), self.assertRaises(ValueError):
                agent.validate_actions({'commands': [command]})
        with self.assertRaises(ValueError):
            agent.validate_actions({'commands': ['/tpa left 0.5', '/tpa stop']})
        for command in ('/tpa left 0.5', '/tpa stop', '/tpa approach', '/tpa attack right 1', '/tpa attack left',
                        agent.WOODEN_SWORD_QUERY, agent.WOODEN_SWORD_CRAFT, 'recipe-query 40', 'recipe-craft 40 20',
                        'collect-wood 10'):
            self.assertEqual(agent.validate_actions({'commands': [command]}), ([command], 0))

    def test_model_wooden_sword_uses_server_result_and_keeps_its_goal_context(self):
        query, craft = agent.WOODEN_SWORD_ACTIONS
        self.post_goal(text='让模型制作木剑', recipeAction=craft)
        self.game.state['recipeAction'] = craft
        queried = dict(itemType=24, accepted=True, started=True, completed=True, code='queried',
                       recipes=[dict(quantity=1)])
        crafted = dict(itemType=24, accepted=True, started=True, completed=True, code='crafted',
                       output=dict(itemType=24, quantity=1, inventorySlot=4),
                       consumed=[dict(itemType=9, quantity=7)])

        def request(command, expected_revision=None, context=None):
            result = self.request(command, expected_revision, context)
            if command == query:
                result.update(skill=queried, reply='注册配方')
            elif command == craft:
                result.update(skill=crafted, reply='已制作木剑并入包。')
            return result

        report = {}
        with patch.object(agent, 'game_request', side_effect=request), \
                patch.object(agent, 'chat', side_effect=[self.action_reply(query), self.action_reply(craft)]) as model:
            agent.host_tick(self.args, report, set())
        result = self.wait_for('goal-result-g1.json')
        self.assertEqual((result['status'], result['summary']), ('succeeded', '已制作木剑并入包。'))
        tool_result = json.loads(model.call_args.args[0][-1]['content'])
        self.assertEqual(tool_result['actions'][0]['skill'], queried)
        self.assertEqual([command for command, _ in self.sent if command != 'status'], [query, craft])
        self.assertTrue(all(identity.get('goalId') == 'g1' for _, identity in self.sent))

    def test_model_wooden_sword_acceptance_is_not_completion(self):
        craft = agent.WOODEN_SWORD_CRAFT
        self.post_goal(text='让模型制作木剑', recipeAction=craft)
        self.game.state['recipeAction'] = craft

        def request(command, expected_revision=None, context=None):
            result = self.request(command, expected_revision, context)
            if command == craft:
                result.update(skill=dict(itemType=24, accepted=True, started=True, completed=False,
                                         code='missing_material'), reply='木材不足。')
            return result

        with patch.object(agent, 'game_request', side_effect=request), \
                patch.object(agent, 'chat', return_value=self.action_reply(craft)):
            agent.host_tick(self.args, {}, set())
        result = self.wait_for('goal-result-g1.json')
        self.assertEqual((result['status'], result['summary']), ('failed', '木材不足。'))

    def test_model_batch_completion_requires_exact_item_and_quantity(self):
        command = 'recipe-craft 40 20'
        for quantity, expected in ((20, 'succeeded'), (5, 'unknown')):
            with self.subTest(produced=quantity):
                self.post_goal(text='让模型制作20支木箭', recipeAction=command)
                self.game.state['recipeAction'] = command

                def request(action, expected_revision=None, context=None):
                    result = self.request(action, expected_revision, context)
                    if action == command:
                        result.update(skill=dict(itemType=40, accepted=True, started=True, completed=True, code='crafted',
                                                 output=dict(itemType=40, quantity=quantity), executions=4),
                                      reply='服务器制作结果')
                    return result

                with patch.object(agent, 'game_request', side_effect=request), \
                        patch.object(agent, 'chat', return_value=self.action_reply(command)):
                    agent.host_tick(self.args, {}, set())
                self.assertEqual(self.wait_for('goal-result-g1.json')['status'], expected)

    def test_model_collection_waits_for_matching_server_result_without_more_model_calls(self):
        for status, quantity, expected in (('succeeded', 13, 'succeeded'), ('failed', 7, 'failed'),
                                           ('cancelled', 4, 'interrupted'), ('succeeded', 7, 'unknown')):
            with self.subTest(status=status, quantity=quantity):
                self.game.state.update(woodAmount=10, goalId='g1', stopRevision=0, woodSkill=None, woodSkillResult=None)
                self.sent.clear()
                self.post_goal(text='让模型收集10个木材', woodAmount=10)
                started = False
                statuses = 0
                progress = dict(id='g1', resource=9, requested=10, acquired=0, status='running', reason='',
                                deadlineTick=self.game.state['tick'] + 7200, accepted=True, started=True)
                terminal = {**progress, 'acquired': quantity, 'status': status, 'reason': '服务器终态'}

                def request(command, expected_revision=None, context=None):
                    nonlocal started, statuses
                    result = self.request(command, expected_revision, context)
                    if command == 'collect-wood 10':
                        started = True
                        result.update(skill=progress)
                    elif command == 'status' and started:
                        statuses += 1
                        self.game.state['tick'] += 1000
                        if statuses >= 4 and status == 'cancelled':
                            self.game.state.update(goalId='replacement', stopRevision=1, woodSkill=None,
                                                   woodSkillResult=terminal)
                        else:
                            self.game.state['woodSkill'] = {
                                **progress, 'acquired': statuses, 'status': 'paused' if statuses == 2 else 'running',
                            } if statuses < 4 else terminal
                        result['state'] = copy.deepcopy(self.game.state)
                    return result

                report = {}
                with patch.object(agent, 'game_request', side_effect=request), patch.object(agent.time, 'sleep'), \
                        patch.object(agent, 'chat', return_value=self.action_reply('collect-wood 10')) as model:
                    agent.host_tick(self.args, report, set())
                result = self.wait_for('goal-result-g1.json')
                self.assertEqual(result['status'], expected)
                self.assertEqual([command for command, _ in self.sent].count('collect-wood 10'), 1)
                self.assertGreaterEqual(statuses, 4)
                model.assert_called_once()
                if expected != 'unknown':
                    self.assertIn(f'{quantity}/10', result['summary'])

    def test_truncated_response_does_not_dispatch_or_claim_completion(self):
        self.post_goal()
        reply = self.action_reply('/tpa right 1')
        reply['choices'][0]['finish_reason'] = 'length'
        report = {}
        with patch.object(agent, 'chat', return_value=reply):
            agent.host_tick(self.args, report, set())
        self.assertEqual(self.wait_for('goal-result-g1.json')['status'], 'unconfirmed')
        self.assertNotIn('/tpa right 1', [command for command, _ in self.sent])
        detailed = json.loads((agent.REPORT_DIR / report['goals'][0]['reportFile']).read_text(encoding='utf-8'))
        self.assertEqual(detailed['outcome'], 'model_truncated')
        self.assertEqual(detailed['turns'][0]['finish_reason'], 'length')

    def test_unconfirmed_goal_reports_actual_rejection(self):
        self.post_goal()

        def blocked(command, expected_revision=None, context=None):
            reply = self.request(command, expected_revision, context)
            if command == '/tpa right 1':
                reply.update(accepted=False, reply='前方地形受阻。')
            return reply

        replies = [self.action_reply('/tpa right 1'),
                   {'choices': [{'message': {'role': 'assistant', 'content': '动作没有执行。'}}]}]
        with patch.object(agent, 'game_request', side_effect=blocked), patch.object(agent, 'chat', side_effect=replies):
            agent.host_tick(self.args, {}, set())
        result = self.wait_for('goal-result-g1.json')
        self.assertEqual(result['status'], 'unconfirmed')
        self.assertEqual(result['summary'], '前方地形受阻。')

    @staticmethod
    def action_reply(command):
        return {'choices': [{'message': {'role': 'assistant', 'content': '', 'tool_calls': [
            {'id': 'call', 'function': {'name': 'game_actions', 'arguments': json.dumps({'commands': [command]})}}]}}]}

    def prepare_dummy(self):
        self.game.state.update(attackWeapon=3507, attackTargetSlot=103,
                               attackTarget={'slot': 103, 'dx': 65, 'dy': 0, 'distancePixels': 65})
        self.game.state['actor'].update(item=3507, attackSequence=0)
        self.args.max_turns = 10
        self.post_goal(text='靠近傀儡，用手上的铜短剑打中一次', attackTargetSlot=103)

    def test_dummy_trial_uses_latest_observation_then_records_miss_and_matching_hit(self):
        self.prepare_dummy()
        observations = []
        commands = iter(('/tpa attack right 1', '/tpa right 0.5', '/tpa attack right 1'))

        def swing(command, expected_revision=None, context=None):
            actor = self.game.state['actor']
            reply = self.request(command, expected_revision, context)
            if command.startswith('/tpa attack'):
                actor['attackSequence'] += 1
                reply['state']['actor']['attackSequence'] = actor['attackSequence']
            elif command == 'status':
                self.game.state['attackTarget']['dx'] = 165 - actor['x']
                reply['state']['attackTarget']['dx'] = self.game.state['attackTarget']['dx']
                if actor['attackTicks']:
                    sequence = actor['attackSequence']
                    other_player_hit = sequence == 1 and actor['attackTicks'] > 6
                    event = dict(kind='projectile-hit', tick=self.game.state['tick'],
                                 attacker=0 if other_player_hit else 1, projectileOwner=1, projectile=938, npc=103,
                                 attackSequence=sequence if sequence == 2 or other_player_hit else 0, damage=5)
                    self.game.state['attackHit'] = reply['state']['attackHit'] = event
                    if sequence == 2:
                        # The bound hit survives even after other events fill the compact history.
                        reply['state']['actor']['combatEvents'] = [event] + [{'kind': 'hurt'}] * 12
                        actor['attackTicks'] = reply['state']['actor']['attackTicks'] = 0
            return reply

        def model(messages, tools=None):
            payload = json.dumps(messages)
            self.assertNotIn('connection-1', payload)
            self.assertNotIn('host-1', payload)
            current = json.loads(messages[1]['content'].split('\n', 2)[2])
            self.assertEqual(current['tick'], self.game.state['tick'])
            observations.append(current)
            return self.action_reply(next(commands))

        report = {}
        with patch.object(agent, 'game_request', side_effect=swing), patch.object(agent, 'chat', side_effect=model), \
                patch.object(agent.time, 'sleep'):
            agent.host_tick(self.args, report, set())
        goal = report['goals'][0]
        self.assertEqual([a['status'] for a in goal['actions']], ['unconfirmed', 'completed', 'completed'])
        self.assertLess(observations[2]['attackTarget']['dx'], observations[0]['attackTarget']['dx'])
        self.assertEqual(self.wait_for('goal-result-g1.json')['status'], 'succeeded')
        detailed = json.loads((agent.REPORT_DIR / goal['reportFile']).read_text(encoding='utf-8'))
        self.assertEqual(detailed['hit']['attackSequence'], 2)
        self.assertEqual(detailed['final_state']['actor']['attackTicks'], 0)
        self.assertIn('reason', detailed['turns'][0]['tools'][0]['result']['actions'][0])
        self.assertEqual(detailed['turns'][2]['observation'], observations[2])

    def test_select_iron_then_hit_slime_and_retreat_after_killing_blow(self):
        self.check_select_swing_then_hit_slime_and_retreat(4, '铁阔剑')

    def test_select_wooden_sword_then_hit_slime_and_retreat(self):
        self.check_select_swing_then_hit_slime_and_retreat(24, '木剑')

    def test_wooden_bow_requires_an_arrow_receipt_bound_to_the_current_attack(self):
        self.check_select_swing_then_hit_slime_and_retreat(39, '木弓')

    def check_select_swing_then_hit_slime_and_retreat(self, weapon, weapon_name):
        self.prepare_dummy()
        state = self.game.state
        state.update(attackWeapon=weapon, attackTargetKind='slime')
        state['attackTarget']['dx'] = 24
        actor = state['actor']
        actor.update(selectedSlot=0, inventory=[{'slot': 0, 'type': 3507}, {'slot': 3, 'type': weapon}])
        commands = iter(('/tpa select 3', '/tpa attack right 1', '/tpa retreat'))
        saw_old_arrow = False

        def game(command, expected_revision=None, context=None):
            nonlocal saw_old_arrow
            if command == '/tpa select 3':
                actor.update(item=weapon, selectedSlot=3)
            if command == '/tpa retreat':
                actor.update(x=52, velocityX=0, navigation={'sequence': 1, 'status': 'arrived', 'targetX': 52})
            reply = self.request(command, expected_revision, context)
            if command.startswith('/tpa attack'):
                actor['attackSequence'] = reply['state']['actor']['attackSequence'] = 1
            elif command == 'status' and actor['attackTicks']:
                hit = dict(kind='item-hit', item=weapon, damage=12, attacker=1, attackSequence=1,
                           npc=103, targetLifeAfter=0, tick=state['tick'])
                if weapon == 39:
                    hit.update(kind='projectile-hit', projectile=1, projectileOwner=1)
                    if not saw_old_arrow:
                        saw_old_arrow = True
                        reply['state']['attackHit'] = dict(hit, attackSequence=0)
                        return reply
                state['attackHit'] = reply['state']['attackHit'] = hit
                state['attackTarget'] = reply['state']['attackTarget'] = None
                actor['attackTicks'] = reply['state']['actor']['attackTicks'] = 0
            return reply

        report = {}
        with patch.object(agent, 'game_request', side_effect=game), patch.object(agent.time, 'sleep'), \
                patch.object(agent, 'chat', side_effect=lambda *args: self.action_reply(next(commands))):
            agent.host_tick(self.args, report, set())
        result = self.wait_for('goal-result-g1.json')
        self.assertEqual(result['status'], 'succeeded')
        self.assertIn(weapon_name, result['summary'])
        self.assertIn('已退避', result['summary'])
        self.assertEqual([a['status'] for a in report['goals'][0]['actions']], ['completed'] * 3)

    def test_stop_during_dummy_attack_exits_without_another_attempt(self):
        self.prepare_dummy()

        def stop_during_swing(command, expected_revision=None, context=None):
            actor = self.game.state['actor']
            if command == 'status' and actor['attackTicks']:
                self.game.state['stopRevision'] += 1
                actor['attackTicks'] = 0
            result = self.request(command, expected_revision, context)
            if command.startswith('/tpa attack'):
                actor['attackSequence'] = result['state']['actor']['attackSequence'] = 1
            return result

        report = {}
        with patch.object(agent, 'game_request', side_effect=stop_during_swing), \
                patch.object(agent, 'chat', return_value=self.action_reply('/tpa attack right 1')):
            agent.host_tick(self.args, report, set())
        self.assertEqual(self.wait_for('goal-result-g1.json')['status'], 'interrupted')
        self.assertEqual([a['status'] for a in report['goals'][0]['actions']], ['interrupted'])
        self.assertEqual(sum(command.startswith('/tpa attack') for command, _ in self.sent), 1)

    def test_dummy_attack_attempt_budget_stops_repeated_misses(self):
        self.prepare_dummy()

        def miss(command, expected_revision=None, context=None):
            result = self.request(command, expected_revision, context)
            if command.startswith('/tpa attack'):
                actor = self.game.state['actor']
                actor['attackSequence'] += 1
                result['state']['actor']['attackSequence'] = actor['attackSequence']
            return result

        report = {}
        with patch.object(agent, 'game_request', side_effect=miss), patch.object(agent.time, 'sleep'), \
                patch.object(agent, 'chat', return_value=self.action_reply('/tpa attack right 1')) as chat:
            agent.host_tick(self.args, report, set())
        self.assertEqual(chat.call_count, 3)
        self.assertEqual(self.wait_for('goal-result-g1.json')['status'], 'budget_exhausted')
        self.assertEqual(sum(command.startswith('/tpa attack') for command, _ in self.sent), 3)

    def test_approach_requires_a_new_confirmed_arrival(self):
        self.prepare_dummy()
        for status in ('arrived', 'blocked'):
            with self.subTest(status=status):
                actor = self.game.state['actor']
                actor.update(x=100, velocityX=0, navigation={'sequence': 1, 'status': 'idle'})
                control = agent.TaskControl(copy.deepcopy(self.game.state))

                def approach(command, expected_revision=None, context=None):
                    if command == '/tpa approach':
                        actor.update(x=145 if status == 'arrived' else 110,
                                     navigation={'sequence': 2, 'status': status, 'targetX': 145})
                    return self.request(command, expected_revision, context)

                with patch.object(agent, 'game_request', side_effect=approach):
                    result = agent.execute_actions(['/tpa approach'], 0, control)
                self.assertEqual(result['actions'][0]['status'], 'completed' if status == 'arrived' else 'blocked')

    def test_multiplayer_host_mode_requires_in_game_goals(self):
        args = SimpleNamespace(agent_mode='multiplayer_server', probe=False, host=True)
        self.assertIsNone(agent.mode_usage_error(args))
        args.goal = 'bypass controller'
        self.assertIsNotNone(agent.mode_usage_error(args))


if __name__ == '__main__':
    unittest.main(verbosity=2)
