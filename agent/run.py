"""Small external Agent using the multiplayer Windows pipe."""
import argparse
import hashlib
import json
import math
import os
from pathlib import Path
import re
import sys
import threading
import time
from types import SimpleNamespace
from urllib import error, request
import uuid

ROOT = Path(__file__).resolve().parents[1]
BRIDGE_DIR = Path(os.environ["TPA_BRIDGE_DIR"]) if os.environ.get("TPA_BRIDGE_DIR") else ROOT / ".local/tModLoader/TPA"
REPORT_DIR = ROOT / ".local/test-results"
WOODEN_SWORD_QUERY = "wooden-sword-recipe"
WOODEN_SWORD_CRAFT = "wooden-sword-craft"
WOODEN_SWORD_ACTIONS = (WOODEN_SWORD_QUERY, WOODEN_SWORD_CRAFT)
RECIPE_COMMAND = re.compile(r"(recipe-query|recipe-craft) ([1-9][0-9]{0,9})(?: ([1-9][0-9]{0,2}))?")
WOOD_COLLECTION_COMMAND = re.compile(r"collect-wood ([1-9][0-9]{0,2})")
WOOD_COLLECTION_WAIT_SECONDS = 180
WOOD_COLLECTION_POLL_SECONDS = 0.5
SKILL_PROTOCOL_VERSION = 1
MULTIPLAYER_COMMAND = re.compile(r"(?:status|/tpa stop|/tpa (?:left|right)(?: [0-9]+(?:\.[0-9]+)?)?"
                                 r"|/tpa (?:approach|retreat)|/tpa select [0-9]{1,2}|/tpa attack (?:left|right)(?: 1)?)")
MULTIPLAYER_TOOL = {
    "type": "function", "function": {
        "name": "game_actions",
        "description": (
            "每次只选一个动作：status、/tpa left [秒数]、/tpa right [秒数]、/tpa stop，"
            "或 /tpa select 槽位、/tpa approach、/tpa attack left 1、/tpa attack right 1、/tpa retreat。"
            "战斗任务从 inventory 选取与 attackWeapon 匹配的已有武器。approach 根据指定目标的当前位置靠近，"
            "蓝史莱姆任务命中后用 retreat 退避；固定傀儡命中后自动结束。wait_seconds 可省略，默认0。"
            "recipe-query 物品ID 查询注册配方；模型制作必须提交 recipeAction 中的原样指令。"
            "recipe-craft 物品ID [产量] 的产量为 1–200，省略时制作一次配方。"
            "兼容 wooden-sword-recipe 和 wooden-sword-craft。以服务器返回的 skill 为结果。"
            "当前目标有 woodAmount 时，使用 collect-wood 加上相同数量，由服务器自行砍树和拾取。"
        ),
        "parameters": {
            "type": "object", "properties": {
                "commands": {"type": "array", "items": {"type": "string"}, "minItems": 1, "maxItems": 1},
                "wait_seconds": {"type": "number", "minimum": 0, "maximum": 15},
            }, "required": ["commands"], "additionalProperties": False,
        },
    },
}
MAX_COMBAT_TURNS = 6
MAX_SLIME_TURNS = 8
MAX_COMBAT_ATTACKS = 3
COMBAT_WEAPONS = {3507: "铜短剑", 4: "铁阔剑", 24: "木剑", 39: "木弓"}


def recipe_command(command):
    if command == WOODEN_SWORD_QUERY:
        return "recipe-query", 24, None
    if command == WOODEN_SWORD_CRAFT:
        return "recipe-craft", 24, 1
    match = RECIPE_COMMAND.fullmatch(command) if isinstance(command, str) else None
    if match:
        action, item_type, quantity = match.groups()
        item_id = int(item_type)
        if item_id <= 2_147_483_647 and (quantity is None or (action == "recipe-craft" and int(quantity) <= 200)):
            return action, item_id, int(quantity) if quantity is not None else None
    return None


def wood_collection_quantity(command):
    match = WOOD_COLLECTION_COMMAND.fullmatch(command) if isinstance(command, str) else None
    quantity = int(match[1]) if match else 0
    return quantity if 1 <= quantity <= 200 else None


def validate_actions(arguments):
    if not isinstance(arguments, dict) or set(arguments) - {"commands", "wait_seconds"}:
        raise ValueError("Expected commands and optional wait_seconds.")
    commands = arguments.get("commands")
    if not isinstance(commands, list) or len(commands) != 1:
        raise ValueError("Choose exactly one multiplayer action per observation.")
    command = commands[0]
    if not isinstance(command, str) or (recipe_command(command) is None and wood_collection_quantity(command) is None
                                       and not MULTIPLAYER_COMMAND.fullmatch(command)):
        raise ValueError("Unsupported game command.")
    parts = command.split()
    if len(parts) == 3 and parts[1] in ("left", "right") and not 0 < float(parts[2]) <= 3:
        raise ValueError("Multiplayer movement must be > 0 and <= 3 seconds.")
    if len(parts) == 3 and parts[1] == "select" and int(parts[2]) >= 50:
        raise ValueError("Inventory slot must be between 0 and 49.")
    wait = arguments.get("wait_seconds", 0)
    if type(wait) not in (int, float) or not math.isfinite(wait) or not 0 <= wait <= 15:
        raise ValueError("wait_seconds must be between 0 and 15.")
    return commands, wait


class TaskInterrupted(RuntimeError):
    def __init__(self, message, state=None):
        super().__init__(message)
        self.state = state


class OutcomeUnknown(RuntimeError):
    pass


class GameSuspended(RuntimeError):
    """The game reports paused: the task is suspended, not cancelled."""


class TickStalled(RuntimeError):
    """The bridge answers, but the world tick is not advancing."""


class Unreachable(RuntimeError):
    """The game did not answer. executed tells whether the request may have run."""

    def __init__(self, message, executed=False):
        super().__init__(message)
        self.executed = executed


INTERRUPTIONS = (TaskInterrupted, GameSuspended, TickStalled, Unreachable, OutcomeUnknown)
SERVER_MODE = "multiplayer_server"
SERVER_NET_MODE = 2
REQUEST_TIMEOUT = 5
RESUME_TIMEOUT = 15
TICK_STALL_SECONDS = 2
IDLE_POLL_SECONDS = 0.2
HEARTBEAT_SECONDS = 5
MODEL_REQUEST_SLOT = threading.BoundedSemaphore(1)
GOAL_TEXT_LIMIT = 500


def _sequences(actor):
    return {"navigation": (actor.get("navigation") or {}).get("sequence"),
            "mining": (actor.get("mining") or {}).get("sequence")}


def _sequence_evidence(before, after):
    old, new = _sequences(before), _sequences(after)
    return {kind: {"before": old[kind], "after": new[kind],
                   "advanced": old[kind] is not None and new[kind] is not None and old[kind] != new[kind]}
            for kind in old}


def _paused_reason(state):
    if state.get("gameMenu"):
        return "menu"
    if state.get("paused"):
        return "paused"
    return None


def _active(actor):
    if not actor:
        return False
    if any(actor.get(key, 0) > 0 for key in
           ("moveTicks", "jumpTicks", "attackTicks", "dropTicks", "mineTicks", "itemAnimation")):
        return True
    return bool((actor.get("navigation") or {}).get("active"))


def game_request(command, expected_revision=None, context=None):
    if (context or {}).get("agentMode") != "multiplayer_server":
        raise RuntimeError("The single-player Agent bridge has been retired; use Host & Play.")
    return pipe_exchange(command, expected_revision, context)


def checked_reply(result, identity):
    if result.get("id") != identity:
        raise RuntimeError("Invalid bridge response id.")
    if result.get("notExecuted"):
        raise Unreachable(result["error"], executed=False)
    if not result.get("ok"):
        raise RuntimeError(result.get("error", "Invalid bridge response."))
    if result.get("interrupted"):
        raise TaskInterrupted(result["reply"], observation(result))
    return result


def multiplayer_pipe():
    name = hashlib.sha256(str(BRIDGE_DIR.resolve()).upper().encode("utf-8")).hexdigest()[:24]
    return rf"\\.\pipe\tpa-mp-v1-{name}"


def pipe_exchange(command, expected_revision=None, context=None):
    if os.name != "nt":
        raise RuntimeError("Multiplayer Agent transport requires Windows.")
    from multiprocessing.connection import Client

    identity = str(uuid.uuid4())
    deadline = time.monotonic() + REQUEST_TIMEOUT
    order = {**(context or {}), "id": identity, "command": command,
             "agentMode": "multiplayer_server", "expectedStopRevision": expected_revision,
             "deadlineMs": int((time.time() + REQUEST_TIMEOUT) * 1000)}
    try:
        connection = Client(multiplayer_pipe(), family="AF_PIPE")
    except OSError as exc:
        raise Unreachable(f"Could not connect to the multiplayer game pipe: {exc}", executed=False) from exc
    with connection:
        if time.monotonic() >= deadline:
            raise Unreachable("The multiplayer request expired before sending.", executed=False)
        try:
            connection.send_bytes(json.dumps(order, ensure_ascii=False).encode("utf-8"))
            if not connection.poll(max(0, deadline - time.monotonic())):
                raise OutcomeUnknown("The multiplayer pipe timed out after sending; execution is unknown.")
            result = json.loads(connection.recv_bytes(1024 * 1024).decode("utf-8"))
        except (OSError, EOFError, ValueError) as exc:
            raise OutcomeUnknown("The multiplayer pipe disconnected or returned an invalid reply; execution is unknown.") from exc
    return checked_reply(result, identity)


def mode_request(mode, command="status", expected_revision=None, context=None):
    return game_request(command, expected_revision, context={**(context or {}), "agentMode": mode})


def multiplayer_identity(state):
    return {"worldSession": state.get("worldSession"),
            "actorGeneration": (state.get("actor") or {}).get("generation"),
            "controllerToken": state.get("controllerToken"), "goalId": state.get("goalId"),
            "hostSession": state.get("hostSession")}


def observation(result):
    state = result["state"]
    compact = {key: state.get(key) for key in
               ("agentMode", "gameMenu", "netMode", "paused", "focused", "worldSession",
                "tick", "stopRevision", "player", "actor", "controllerSlot", "controllerToken", "goalId", "hostSession",
                "attackTargetSlot", "attackTarget", "attackTargetKind", "attackWeapon", "attackHit", "woodCollection",
                "recipeAction", "woodAmount", "woodSkill", "woodSkillResult", "goalAcknowledged", "craftResult", "activity",
                "modelInputActive", "modelActionInterrupted", "inputOwner")}
    compact.update(skillProtocol=state.get("skillProtocol"), pickupItemType=state.get("pickupItemType"),
                   planAuthorization=state.get("planAuthorization"))
    if compact["actor"]:
        compact["actor"] = dict(compact["actor"])
        compact["actor"]["combatEvents"] = compact["actor"].get("combatEvents", [])[-12:]
    return compact


def multiplayer_model_state(state):
    actor = state.get("actor") or {}
    return {"tick": state["tick"], "recipeAction": state.get("recipeAction"), "woodAmount": state.get("woodAmount"),
            "inputOwner": state.get("inputOwner"), "pickupItemType": state.get("pickupItemType"),
            "attackTarget": state.get("attackTarget"),
            "attackTargetKind": state.get("attackTargetKind"), "attackWeapon": state.get("attackWeapon"),
            "attackHit": state.get("attackHit"), "actor": {
                key: actor[key] for key in ("x", "y", "velocityX", "life", "dead", "item", "selectedSlot", "inventory",
                                           "direction", "moveTicks", "attackTicks", "itemAnimation", "blockedReason")
                if key in actor}}


class TaskControl:
    def __init__(self, state):
        if state.get("stopRevision") is None:
            raise RuntimeError("Rebuild/reload the mod: this Agent requires stopRevision support.")
        self.revision = state["stopRevision"]
        self.state = state
        self.takeover = False
        self.evidence = None
        self.identity = multiplayer_identity(state)
        self.target_slot = state.get("attackTargetSlot")
        self.slime_trial = state.get("attackTargetKind") == "slime"
        self.weapon = state.get("attackWeapon")
        self.attack_attempts = 0
        self.target_hit = None
        self.last_model_observation = None
        self.model_requests_remaining = None
        self.tools = [MULTIPLAYER_TOOL]
        self.skills = {}
        self.plan_context = None
        actor = state.get("actor") or {}
        self.actor_slot = actor.get("slot")
        self.actor_death = (actor.get("deathCount"), actor.get("respawnCount"))

    def update(self, reply):
        self.state = observation(reply)
        actor = self.state.get("actor") or {}
        if actor.get("slot") is not None:
            self.actor_slot = actor.get("slot")
            self.actor_death = (actor.get("deathCount"), actor.get("respawnCount"))

    def observe(self):
        self.update(self.request("status"))
        if self.state["stopRevision"] != self.revision:
            raise TaskInterrupted("User stopped/removed the AI; old task cancelled.")
        if self.state["gameMenu"] or self.state["netMode"] != SERVER_NET_MODE:
            raise TaskInterrupted("The configured game world is no longer running.")
        if multiplayer_identity(self.state) != self.identity:
            raise TaskInterrupted("The multiplayer goal, controller or AI identity changed.")
        if self.target_slot is not None and not (self.state.get("attackTarget") or self.state.get("attackHit")):
            raise TaskInterrupted("指定战斗目标已消失。", self.state)
        if self.state["paused"]:
            raise GameSuspended("The game is paused; no new command was dispatched.")
        return self.state

    def request(self, command, revision=None, arguments=None):
        return mode_request(SERVER_MODE, command, revision, {**(arguments or {}), **self.identity})

    def resume(self):
        """Wait out a pause or outage, then prove this task still owns the AI."""
        before = self.state.get("actor") or {}
        deadline = time.monotonic() + RESUME_TIMEOUT
        while time.monotonic() <= deadline:
            try:
                state = observation(self.request("status"))
            except (Unreachable, OutcomeUnknown):
                time.sleep(0.1)
                continue
            if state["stopRevision"] != self.revision:
                raise TaskInterrupted("User stopped/removed the AI while the task was suspended.")
            if state["gameMenu"] or state["netMode"] != SERVER_NET_MODE:
                raise TaskInterrupted("The configured game world is no longer running.")
            if multiplayer_identity(state) != self.identity:
                raise TaskInterrupted("The multiplayer goal, controller or AI identity changed during recovery.")
            actor = state.get("actor") or {}
            if (actor.get("slot") != self.actor_slot or
                    (actor.get("deathCount"), actor.get("respawnCount")) != self.actor_death):
                raise TaskInterrupted("The AI was removed, died or replaced while the task was suspended.")
            self.state = state
            if state["paused"]:
                time.sleep(0.1)
                continue
            if not _active(actor):
                self.evidence = _sequence_evidence(before, actor)
                return state
            if not self.takeover:
                # A stale input is still running: cancel it before this task stops dispatching.
                self.update(self.request("/tpa stop", self.revision))
                self.revision = self.state["stopRevision"]
                self.takeover = True
            time.sleep(0.1)
        raise OutcomeUnknown("The game did not recover in time; the action outcome stays unknown.")

    def recover(self, exc):
        """Classify an interruption, try to reclaim the task, and keep the evidence."""
        kind = ("cancelled" if isinstance(exc, TaskInterrupted) else
                "paused" if isinstance(exc, GameSuspended) else
                "tick_stalled" if isinstance(exc, TickStalled) else
                "unreachable" if isinstance(exc, Unreachable) else "unknown")
        record = {"kind": kind, "error": str(exc), "executed": getattr(exc, "executed", None),
                  "paused_reason": _paused_reason(self.state), "resume": None}
        if kind == "cancelled":
            if getattr(exc, "state", None) is not None:
                self.state = exc.state
            record["evidence"] = self.evidence
            return record
        try:
            self.state = self.resume()
        except TaskInterrupted as cancelled:
            record.update(kind="cancelled", error=str(cancelled), resume={"resumed": False, "cancelled": True})
            self.state = cancelled.state or self.state
        except (Unreachable, GameSuspended, TickStalled, OutcomeUnknown) as failed:
            record["resume"] = {"resumed": False, "reason": str(failed)}
        else:
            record["resume"] = {"resumed": True, "takeover": self.takeover}
        record["evidence"] = self.evidence
        return record

    def wait(self, seconds=0, action=False, actor_before=None, attack_sequence=None):
        start = self.state["tick"]
        last_tick, progressed = start, time.monotonic()
        deadline = progressed + seconds + 20
        while True:
            state = self.state
            actor = state.get("actor")
            if actor_before and (not actor or actor["dead"] or
                    any(actor[key] != actor_before[key] for key in ("deathCount", "respawnCount"))):
                raise TaskInterrupted("AI died or was replaced; remaining actions cancelled.")
            if attack_sequence is not None:
                hit = state.get("attackHit") or {}
                matching_weapon = (
                    self.weapon == 3507 and hit.get("kind") == "projectile-hit" and
                    hit.get("projectile") == 938 and hit.get("projectileOwner") == self.actor_slot
                ) or (self.weapon in (4, 24) and hit.get("kind") == "item-hit" and hit.get("item") == self.weapon)
                matching_weapon = matching_weapon or (
                    self.weapon == 39 and hit.get("kind") == "projectile-hit" and hit.get("item") == 39
                    and hit.get("projectile") == 1 and hit.get("projectileOwner") == self.actor_slot
                )
                if (matching_weapon and hit.get("attackSequence") == attack_sequence and hit.get("tick", -1) >= start
                        and hit.get("npc") == self.target_slot and hit.get("attacker") == self.actor_slot
                        and hit.get("damage", 0) > 0):
                    self.target_hit = hit
                    if actor.get("attackTicks", 0):
                        raise OutcomeUnknown("The server recorded the hit without ending the attack input.")
                    if not self.slime_trial or actor.get("itemAnimation", 0) == 0:
                        return state
            claimed = state.get("modelInputActive")
            active = action and (claimed if isinstance(claimed, bool) else _active(actor))
            if action and state.get("modelActionInterrupted") is True:
                return state
            if not active and state["tick"] - start >= math.ceil(seconds * 60):
                return state
            now = time.monotonic()
            if state["tick"] != last_tick:
                last_tick, progressed = state["tick"], now
            if state["paused"]:
                raise GameSuspended("The game is paused; the action was suspended, not cancelled.")
            if now - progressed > TICK_STALL_SECONDS:
                raise TickStalled("The world tick stopped advancing; action completion is unknown.")
            if now > deadline:
                raise OutcomeUnknown("The action did not finish before its deadline; completion is unknown.")
            time.sleep(0.1)
            self.observe()

    def wait_for_wood(self, requested, progress):
        goal_id = self.identity["goalId"]

        def same_collection(result):
            return (isinstance(result, dict) and result.get("id") == goal_id and result.get("resource") == 9
                    and result.get("requested") == requested and type(result.get("acquired")) is int
                    and result["acquired"] >= 0)

        server_deadline = progress.get("deadlineTick") if isinstance(progress, dict) else None
        last_tick = self.state["tick"]
        progressed = time.monotonic()
        deadline = progressed + WOOD_COLLECTION_WAIT_SECONDS
        while True:
            if not same_collection(progress):
                raise OutcomeUnknown("服务器未返回本目标的木材采集进度。")
            status = progress.get("status")
            if status == "succeeded":
                if progress["acquired"] < requested:
                    raise OutcomeUnknown("服务器没有确认足量木材实际入包。")
                return progress
            if status in ("rejected", "failed", "cancelled"):
                return progress
            if status not in ("running", "paused") or type(server_deadline) is not int or progress.get("deadlineTick") != server_deadline:
                raise OutcomeUnknown("服务器返回的木材采集状态或时限无效。")

            tick = self.state["tick"]
            now = time.monotonic()
            if tick != last_tick:
                last_tick, progressed = tick, now
            if tick > server_deadline + 6 or now >= deadline:
                raise OutcomeUnknown("等待木材采集终态超时。")
            if now - progressed > TICK_STALL_SECONDS:
                raise TickStalled("游戏更新已停滞，未能确认木材采集终态。")
            time.sleep(WOOD_COLLECTION_POLL_SECONDS)
            try:
                self.observe()
            except TaskInterrupted:
                cancelled = self.state.get("woodSkillResult")
                if same_collection(cancelled) and cancelled.get("status") == "cancelled":
                    return cancelled
                raise
            progress = self.state.get("woodSkill")


def chat_interruptibly(messages, control):
    # Only the network call runs in the daemon thread; game requests stay serialized here.
    slot = MODEL_REQUEST_SLOT
    while not slot.acquire(timeout=0.2):
        control.observe()
    try:
        control.observe()
        if messages:
            current = {**multiplayer_model_state(control.state),
                       "modelRequestsRemaining": control.model_requests_remaining,
                       "attackAttemptsRemaining": (MAX_COMBAT_ATTACKS - control.attack_attempts
                                                   if control.target_slot is not None else 0)}
            if control.state.get("planAuthorization"):
                control.plan_context = read_plan(control)
                current["plan"] = control.plan_context
            control.last_model_observation = current
            goal = {**messages[1], "content": messages[1]["content"] +
                    "\n最新状态：\n" + json.dumps(current, ensure_ascii=False)}
            messages = [messages[0], goal, *messages[2:]]
    except BaseException:
        slot.release()
        raise
    finished = threading.Event()
    result = {}

    def fetch():
        try:
            result["reply"] = chat(messages, control.tools)
        except Exception as exc:
            result["error"] = exc
        finally:
            slot.release()
            finished.set()

    threading.Thread(target=fetch, daemon=True).start()
    while not finished.wait(0.2):
        control.observe()
    control.observe()  # A stop wins even when the API finishes at the same time.
    if "error" in result:
        raise result["error"]
    return result["reply"]


def prepare_skill_tools(control, messages):
    if control.state.get("skillProtocol") != SKILL_PROTOCOL_VERSION:
        return
    reply = control.request("skill-list", control.revision, {"version": SKILL_PROTOCOL_VERSION})
    if not reply.get("accepted") or reply.get("version") != SKILL_PROTOCOL_VERSION:
        raise TaskInterrupted("服务器未确认当前目标的技能目录。")
    advertised = reply["skills"]
    control.skills = {skill["id"]: skill for skill in advertised if skill["allowed"]}
    structured = {"type": "function", "function": {
        "name": "game_skill", "description": "按服务端目录调用一项技能。只读技能可在同一轮一起查询。",
        "parameters": {"type": "object", "properties": {
            "skill": {"type": "string", "enum": list(control.skills)},
            "arguments": {"type": "object"}
        }, "required": ["skill", "arguments"], "additionalProperties": False}
    }}
    control.tools = [structured] if control.state.get("pickupItemType") is not None else [structured, MULTIPLAYER_TOOL]
    plan_actions = [skill for skill in advertised if skill.get("planAllowed")]
    if control.state.get("planAuthorization"):
        steps = {"type": "array", "maxItems": 6, "items": {"type": "object", "properties": {
            "skill": {"type": "string", "enum": [s["id"] for s in plan_actions]}, "arguments": {"type": "object"}},
            "required": ["skill", "arguments"], "additionalProperties": False}}
        control.tools = [structured, {"type": "function", "function": {
            "name": "submit_plan", "description": "提交下一段计划，游戏服务端执行并逐步取证。",
            "parameters": {"type": "object", "properties": {"steps": steps},
                           "required": ["steps"], "additionalProperties": False}}}]
    messages[0]["content"] += "\n当前服务端已授权技能及参数：" + json.dumps(
        {"authorization": reply["authorization"], "skills": list(control.skills.values()),
         "planSkills": plan_actions}, ensure_ascii=False)


def read_plan(control):
    reply = control.request("plan-status", control.revision, {"version": SKILL_PROTOCOL_VERSION})
    plan = reply.get("plan")
    if not reply.get("accepted") or not isinstance(plan, dict) or plan.get("goalId") != control.identity["goalId"]:
        raise OutcomeUnknown("无法核对该目标的计划执行记录。")
    return plan


def execute_plan(arguments, control):
    context = control.plan_context
    if (not isinstance(arguments, dict) or set(arguments) != {"steps"} or
            not isinstance(arguments["steps"], list) or not isinstance(context, dict)):
        raise ValueError("需要基于最新观察提交步骤数组。")
    submission = uuid.uuid4().hex
    try:
        reply = control.request("plan-submit", control.revision, {
            "version": SKILL_PROTOCOL_VERSION, "submission_id": submission,
            "expected_version": context["version"], "observation_tick": context["observationTick"],
            "steps": arguments["steps"]})
    except OutcomeUnknown:
        # The proposal may already be executing. Read its receipt once, never submit it again.
        plan = read_plan(control)
        if plan.get("submissionId") != submission:
            raise OutcomeUnknown("计划提交结果未知，未重复发送。")
    else:
        if not reply.get("accepted"):
            return {"accepted": False, "reasonCode": reply.get("reasonCode"), "description": reply.get("reply")}
        plan = reply.get("plan")
    limit = time.monotonic() + 220
    while isinstance(plan, dict) and plan.get("id") == context.get("id") and plan.get("goalId") == context.get("goalId"):
        status = plan.get("status")
        if status == "replanning":
            return {"accepted": True, "data": plan, "description": plan.get("description")}
        terminal = {"succeeded": "goal_succeeded", "cancelled": "interrupted", "partial": "partial",
                    "failed": "failed", "unknown": "unknown"}.get(status)
        if terminal:
            return {"accepted": True, "terminal": terminal, "data": plan, "description": plan.get("description")}
        if status not in ("executing", "paused") or time.monotonic() >= limit:
            break
        time.sleep(0.4)
        plan = read_plan(control)
    raise OutcomeUnknown("未能确认计划终态。")


def valid_recipe_result(skill, action, item_type, quantity):
    if not isinstance(skill, dict) or skill.get("itemType") != item_type:
        raise OutcomeUnknown("服务器未返回可核对的配方或制作结果。")
    if skill.get("completed") is True and action == "recipe-craft":
        output = skill.get("output")
        if (not isinstance(output, dict) or output.get("itemType") != item_type or
                type(output.get("quantity")) is not int or output["quantity"] <= 0 or
                (output["quantity"] != quantity if quantity is not None else skill.get("executions") != 1)):
            raise OutcomeUnknown("服务器未确认授权产量实际入包。")


def read_skill_task(control):
    reply = control.request("skill-status", control.revision,
                            {"version": SKILL_PROTOCOL_VERSION, "task_id": control.identity["goalId"]})
    if not reply.get("accepted") or reply.get("taskId") != control.identity["goalId"]:
        raise OutcomeUnknown("没有可确认的技能记录，未重发写入请求。")
    if not isinstance(reply.get("task"), dict):
        raise OutcomeUnknown("服务器未返回可核对的技能执行状态。")
    return reply["task"]


def wait_for_recipe(control, receipt):
    until = time.monotonic() + 30
    while receipt.get("code") == "approaching_station":
        if time.monotonic() >= until:
            raise OutcomeUnknown("未能确认到站制作的终态，请核对实际库存。")
        time.sleep(0.25)
        receipt = read_skill_task(control)
    return receipt


def wait_for_pickup(control, task):
    until = time.monotonic() + 30
    while task.get("id") == control.identity["goalId"] and task.get("kind") == "pickup":
        status = task.get("status")
        if status not in ("accepted", "running", "paused"):
            if status not in ("succeeded", "partial", "failed", "cancelled", "unknown"):
                break
            if status in ("succeeded", "partial"):
                evidence = task.get("evidence") or {}
                if (task.get("committed") is not True or evidence.get("item") != control.state["pickupItemType"]
                        or type(evidence.get("received")) is not int or evidence["received"] <= 0):
                    break
            return task
        if time.monotonic() >= until:
            break
        time.sleep(0.25)
        task = read_skill_task(control)
    raise OutcomeUnknown("未能确认拾取终态，请核对实际库存。")


def execute_game_skill(arguments, control, requested_recipe):
    if (not isinstance(arguments, dict) or set(arguments) != {"skill", "arguments"} or
            not isinstance(arguments["skill"], str) or arguments["skill"] not in control.skills or
            not isinstance(arguments["arguments"], dict)):
        raise ValueError("技能及参数必须符合当前服务端目录。")
    skill = arguments["skill"]
    parameters = arguments["arguments"]
    definition = control.skills[skill]
    started = time.monotonic()
    try:
        reply = control.request("skill-call", control.revision, {"version": SKILL_PROTOCOL_VERSION, **arguments})
    except OutcomeUnknown:
        if definition["mode"] == "read":
            raise
        # The write may have reached the server. Reconcile the goal's receipt instead of replaying it.
        receipt = read_skill_task(control)
        reply = {"accepted": True, "task": receipt, "skill": receipt}
        if skill == "collect_wood" and receipt.get("status") in ("running", "paused"):
            control.observe()
    result = {"skill": skill, "accepted": reply.get("accepted", False),
              "reasonCode": reply.get("reasonCode"), "description": reply.get("reply"),
              "elapsedMs": round((time.monotonic() - started) * 1000)}
    if not result["accepted"]:
        return result
    if "state" in reply:
        control.update(reply)
    if skill == "pickup_item":
        receipt = wait_for_pickup(control, reply.get("task") or {})
        result.update(terminal={"succeeded": "goal_succeeded", "cancelled": "interrupted", "unknown": "unknown"}
                      .get(receipt["status"], "failed"), data=receipt, description=receipt["description"])
    elif skill == "collect_wood":
        receipt = control.wait_for_wood(parameters["quantity"], reply["skill"])
        result.update(terminal={"succeeded": "goal_succeeded", "cancelled": "interrupted"}.get(receipt["status"], "failed"),
                      data=receipt, description=receipt["reason"])
    elif skill in ("query_recipe", "craft_item"):
        action = "recipe-query" if skill == "query_recipe" else "recipe-craft"
        item_type, quantity = parameters["item_id"], parameters.get("quantity")
        receipt = reply["skill"]
        valid_recipe_result(receipt, action, item_type, quantity)
        if action == "recipe-craft":
            receipt = wait_for_recipe(control, receipt)
            valid_recipe_result(receipt, action, item_type, quantity)
        result.update(data=receipt, description=receipt.get("message", reply.get("reply")))
        if requested_recipe == (action, item_type, quantity):
            result["terminal"] = ("goal_succeeded" if receipt.get("completed") is True else
                                  "interrupted" if receipt.get("code") == "cancelled" else "failed")
    else:
        result["data"] = reply.get("data")
        data = result["data"]
        if (skill == "query_nearby_items" and control.state.get("pickupItemType") is not None
                and isinstance(data, dict)
                and (data.get("hasAuthorizedDrop") is False
                     or ("hasAuthorizedDrop" not in data and data.get("items") == []))):
            item = data.get("requestedItemName") or "指定物品"
            result.update(terminal="failed", reasonCode="no_target", description=f"附近没有找到掉落的{item}。")
    return result


def prepare_tool_batch(calls, skills):
    """Classify from the authorized server catalog before dispatching any action."""
    reads, actions = [], []
    for call in calls:
        name = arguments = parse_error = None
        try:
            function = call["function"]
            name = function["name"]
            arguments = json.loads(function["arguments"])
        except (KeyError, TypeError, ValueError) as exc:
            parse_error = str(exc)
        skill = arguments.get("skill") if name == "game_skill" and isinstance(arguments, dict) else None
        read_only = isinstance(skill, str) and skills.get(skill, {}).get("mode") == "read"
        (reads if read_only else actions).append((call["id"], name, arguments, read_only, parse_error))
    # Legacy actions and plan submissions can write even without a skill catalog entry.
    return reads + actions, len(actions) > 1


def execute_actions(commands, wait, control):
    actions = []
    try:
        return _execute_actions(commands, wait, control, actions)
    except INTERRUPTIONS as exc:
        record = control.recover(exc)
        cancelled = record["kind"] == "cancelled"
        if actions and actions[-1]["status"] == "running":
            actions[-1].update(status="interrupted" if cancelled else "unknown",
                               reason=record["error"], state=control.state,
                               interruption=record["kind"], evidence=record["evidence"])
        return {"ok": False, "outcome": "interrupted" if cancelled else "unknown",
                "error": record["error"], "interruption": record["kind"],
                "paused_reason": record["paused_reason"], "evidence": record["evidence"],
                "resume": record["resume"], "actions": actions, "state": control.state}


def _execute_actions(commands, wait, control, actions):
    for command in commands:
        before = control.observe()
        entry = {"command": command, "start_tick": before["tick"], "status": "running"}
        server_attack = command.startswith("/tpa attack ")
        entry["observationBefore"] = multiplayer_model_state(before)
        actions.append(entry)
        if command == "/tpa approach" and control.target_slot is None:
            entry.update(status="rejected", reason="靠近动作需要已分配的战斗目标。", state=before)
            break
        if server_attack:
            previous = before.get("actor") or {}
            if (control.target_slot is None or control.attack_attempts >= MAX_COMBAT_ATTACKS or
                    control.weapon not in COMBAT_WEAPONS or previous.get("item") != control.weapon or
                    previous.get("itemAnimation", 0) != 0):
                entry.update(status="rejected", reason="攻击需要指定目标、已就绪的指定武器和剩余次数。", state=before)
                break
        try:
            reply = control.request(command, control.revision)
        except OutcomeUnknown:
            recipe = recipe_command(command)
            if not recipe or recipe[0] != "recipe-craft":
                raise
            # Recover the server commit by identity. Never repeat the write on a timeout.
            try:
                observed = control.observe()
            except TaskInterrupted:
                observed, commit = control.state, read_skill_task(control)
            else:
                commit = observed.get("craftResult")
                if not commit or not commit.get("completed"):
                    if (observed.get("worldWork") or {}).get("kind") != "recipe_craft":
                        raise
                    commit = read_skill_task(control)
            reply = {"accepted": True, "state": observed, "skill": commit, "reply": commit["message"]}
        control.update(reply)
        if command == "/tpa stop":
            control.revision = control.state["stopRevision"]
        entry["reply"] = reply["reply"]
        wood_quantity = wood_collection_quantity(command)
        if wood_quantity is not None:
            skill = reply.get("skill")
            if skill is None and reply.get("accepted") is False:
                entry.update(status="rejected", reason=reply["reply"], end_tick=control.state["tick"], state=control.state)
                return {"ok": False, "actions": actions, "state": control.state}
            skill = control.wait_for_wood(wood_quantity, skill)
            status = skill["status"]
            entry.update(skill=skill, status={"succeeded": "completed", "cancelled": "interrupted"}.get(status, "rejected"),
                         reason=skill["reason"], end_tick=control.state["tick"], state=control.state)
            return {"ok": status == "succeeded", "actions": actions, "state": control.state}
        recipe_request = recipe_command(command)
        if recipe_request is not None:
            action, item_type, quantity = recipe_request
            skill = reply.get("skill")
            if skill is None and reply.get("accepted") is False:
                entry.update(status="rejected", reason=reply["reply"], end_tick=control.state["tick"], state=control.state)
                return {"ok": False, "actions": actions, "state": control.state}
            valid_recipe_result(skill, action, item_type, quantity)
            if action == "recipe-craft":
                skill = wait_for_recipe(control, skill)
                valid_recipe_result(skill, action, item_type, quantity)
            completed = reply.get("accepted") is True and skill.get("completed") is True
            entry.update(skill=skill, reply=skill.get("message", reply["reply"]), status="completed" if completed else
                         "interrupted" if skill.get("code") == "cancelled" else "rejected",
                         reason=None if completed else skill.get("message", reply["reply"]),
                         end_tick=control.state["tick"], state=control.state)
            return {"ok": completed, "actions": actions, "state": control.state}
        if not reply.get("accepted", False):
            entry.update(status="rejected", state=control.state)
            break
        parts = command.split()
        timed = len(parts) > 1 and parts[1] in ("left", "right", "attack", "approach", "retreat")
        previous = before.get("actor")
        sequence = None
        if server_attack:
            control.attack_attempts += 1
            entry["attempt"] = control.attack_attempts
            sequence = (control.state.get("actor") or {}).get("attackSequence")
            if type(sequence) is not int or sequence == previous.get("attackSequence"):
                raise OutcomeUnknown("Attack input was accepted without a new server attack sequence.")
            entry.update(attackSequence=sequence, start_tick=control.state["tick"])
        after = (control.wait(action=True, actor_before=previous, attack_sequence=sequence) if timed else control.state)
        actor = after.get("actor")
        entry.update(status="completed", end_tick=after["tick"], state=after)
        if timed and after.get("modelActionInterrupted") is True and not (server_attack and control.target_hit is not None):
            entry.update(status="blocked", reason="原生消耗品中断了本次动作，原目标仍有效。")
            break
        if len(parts) > 1 and parts[1] in ("approach", "retreat"):
            nav = (actor or {}).get("navigation") or {}
            previous_nav = (before.get("actor") or {}).get("navigation") or {}
            entry["navigation"] = nav
            arrived = (nav.get("status") == "arrived" and nav.get("sequence") != previous_nav.get("sequence") and
                       nav.get("targetX") is not None and abs(actor["x"] - nav["targetX"]) <= 8 and
                       abs(actor.get("velocityX", 0)) <= 0.15)
            if not arrived:
                entry.update(status="blocked" if nav.get("status") == "blocked" else "unconfirmed",
                             reason=nav.get("reason") or "Target arrival was not confirmed.")
                break
        if len(parts) > 1 and parts[1] == "select":
            if actor.get("selectedSlot") != int(parts[2]) or actor.get("item") != control.weapon:
                entry.update(status="unconfirmed", reason="未确认指定武器已选中。")
                break
        if timed and previous and actor:
            entry.update(deltaX=actor["x"] - previous["x"], deltaY=actor["y"] - previous["y"], input_finished=True)
            if parts[1] in ("left", "right"):
                direction = -1 if parts[1] == "left" else 1
                if actor.get("blockedReason") or entry["deltaX"] * direction <= 2:
                    entry.update(status="blocked", reason=actor.get("blockedReason") or
                                 "No meaningful movement in the requested direction was observed.")
                    break
            if server_attack:
                if control.target_hit is None:
                    entry.update(status="unconfirmed", reason="这次出招未命中指定目标。")
                elif control.target_hit["kind"] == "item-hit":
                    entry["item_hits"] = [control.target_hit]
                else:
                    entry["projectile_hit"] = control.target_hit
    state = control.state if control.target_hit is not None and not control.slime_trial else control.wait(wait)
    return {"ok": all(action["status"] == "completed" for action in actions), "actions": actions, "state": state}


def chat(messages, tools=None, max_tokens=None, timeout=45):
    key = os.environ.get("TPA_API_KEY", "")
    if not key:
        raise RuntimeError("TPA_API_KEY is not configured.")
    payload = {
        "model": os.environ.get("TPA_API_MODEL", "deepseek-flash"),
        "thinking": {"type": os.environ.get("TPA_API_THINKING", "disabled")},
        "max_tokens": max_tokens or int(os.environ.get("TPA_API_MAX_TOKENS", "1024")),
        "messages": messages,
    }
    if tools:
        payload["tools"] = tools
    url = os.environ.get("TPA_API_BASE_URL", "https://api.deepseek.com").rstrip("/") + "/chat/completions"
    req = request.Request(url, json.dumps(payload, ensure_ascii=False).encode("utf-8"), headers={
        "Authorization": f"Bearer {key}", "Content-Type": "application/json",
    })
    try:
        with request.urlopen(req, timeout=timeout) as reply:
            return json.load(reply)
    except error.HTTPError as exc:
        detail = exc.read().decode("utf-8", errors="replace").replace(key, "[REDACTED]")[:400]
        raise RuntimeError(f"API HTTP {exc.code}: {detail}") from None
    except error.URLError as exc:
        raise RuntimeError(f"模型连接失败：{exc.reason}") from None


def run(args, report, expected=None):
    if args.check_api:
        reply = chat([{"role": "user", "content": "只回复OK"}], max_tokens=8)
        report.update(outcome="api_connected", model=reply.get("model"), usage=reply.get("usage"))
        print(f"API connected: model={reply.get('model')}, reply={reply['choices'][0]['message'].get('content')}", flush=True)
        return
    mode = SERVER_MODE
    initial = observation(mode_request(mode, context=expected))
    if initial["gameMenu"] or initial["netMode"] != SERVER_NET_MODE or initial["paused"]:
        raise RuntimeError("Enter a running world matching the Agent mode.")
    validate_snapshot(initial, mode)
    if not expected or any(expected.get(key) != value for key, value in multiplayer_identity(initial).items()):
        raise TaskInterrupted("The multiplayer goal identity expired before execution.")
    if initial["stopRevision"] != expected.get("stopRevision"):
        raise TaskInterrupted("A stop was issued before the task started; this goal is expired.")
    goal = args.goal
    report.update(goal=goal, initial_state=initial, turns=[], outcome="budget_exhausted")
    control = TaskControl(initial)
    requested_recipe = recipe_command(initial["recipeAction"])
    combat_trial = control.target_slot is not None
    max_turns = min(args.max_turns, MAX_SLIME_TURNS if control.slime_trial else MAX_COMBAT_TURNS) if combat_trial else args.max_turns
    if initial["planAuthorization"] is not None:
        max_turns = min(max_turns, 12)
    if combat_trial:
        report["summary"] = "未确认命中指定目标。"
    messages = [
        {"role": "system", "content": (ROOT / "agent/prompts/multiplayer.md").read_text(encoding="utf-8")},
        {"role": "user", "content": goal},
    ]
    try:
        prepare_skill_tools(control, messages)
        for turn in range(1, max_turns + 1):
            control.model_requests_remaining = max_turns - turn
            print(f"Model request {turn}/{max_turns}", flush=True)
            request_started = time.monotonic()
            reply = chat_interruptibly(messages, control)
            choice = reply["choices"][0]
            message = choice["message"]
            entry = {"model": reply.get("model"), "usage": reply.get("usage"), "assistant": message, "tools": [],
                     "finish_reason": choice.get("finish_reason"),
                     "modelElapsedMs": round((time.monotonic() - request_started) * 1000)}
            entry["observation"] = control.last_model_observation
            report["turns"].append(entry)
            messages.append(message)
            if message.get("content") and initial["pickupItemType"] is None and initial["planAuthorization"] is None:
                print(message["content"], flush=True)
            calls = message.get("tool_calls", [])
            if choice.get("finish_reason") == "length":
                report.update(outcome="model_truncated", summary="模型回复达到长度上限，未确认任务完成。")
                break
            if not calls:
                if initial["planAuthorization"] is not None:
                    report.update(outcome="task_unconfirmed", summary="未提交可确认的后续计划。")
                    break
                if initial["pickupItemType"] is not None:
                    observed = next((tool["result"].get("data")
                                     for past in reversed(report["turns"]) for tool in reversed(past["tools"])
                                     if tool["result"].get("skill") == "query_nearby_items"
                                     and tool["result"].get("accepted")), None)
                    matching = [item for item in (observed or {}).get("items", []) if item.get("matchesAuthorization")]
                    summary = ("附近有匹配掉落物，但背包没有空间。" if matching and not any(i.get("spaceAvailable") for i in matching)
                               else "尚未取得服务器确认的拾取结果。")
                    report.update(outcome="task_unconfirmed", summary=summary)
                    break
                moved = any(action["status"] == "completed" and action["command"].startswith(("/tpa left", "/tpa right"))
                            for past in report["turns"] for tool in past["tools"]
                            for action in tool["result"].get("actions", []))
                if combat_trial or not moved:
                    rejected = next((a.get("reason") or a.get("reply")
                                     for turn in reversed(report["turns"])
                                     for tool in reversed(turn["tools"])
                                     for a in reversed(tool["result"].get("actions", []))
                                     if a.get("status") in ("rejected", "blocked") and (a.get("reason") or a.get("reply"))), None)
                    report.update(outcome="task_unconfirmed", summary=rejected or report.get("summary") or
                                  message.get("content") or "没有可确认的动作结果。")
                else:
                    report.update(outcome="model_finished", summary=message.get("content", ""))
                break
            if len(calls) > 4:
                raise RuntimeError("Too many tool batches in one response.")
            batch, multiple_writes = prepare_tool_batch(calls, control.skills)
            terminal = None
            for call_id, tool_name, arguments, read_only, parse_error in batch:
                try:
                    if parse_error is not None:
                        raise ValueError(parse_error)
                    if not read_only and multiple_writes:
                        raise ValueError("同一轮最多提交一个写操作。本轮写操作均未执行。")
                    if not read_only and terminal is not None:
                        raise ValueError("只读查询已确认目标终态，本轮写操作未执行。")
                    if tool_name == "game_skill" and control.skills:
                        result = execute_game_skill(arguments, control, requested_recipe)
                        commands = None
                    elif tool_name == "submit_plan" and initial["planAuthorization"] is not None:
                        result = execute_plan(arguments, control)
                        commands = None
                    elif tool_name == "game_actions" and initial["pickupItemType"] is None and initial["planAuthorization"] is None:
                        commands, wait = validate_actions(arguments)
                    else:
                        raise ValueError("Unknown tool.")
                except (ValueError, TypeError) as exc:
                    result = {"ok": False, "error": str(exc)}
                else:
                    if commands is not None:
                        print(f"Model actions: {commands}; wait={wait}s", flush=True)
                        result = execute_actions(commands, wait, control)
                        for action in result["actions"]:
                            hits = len(action.get("item_hits", [])) + int("projectile_hit" in action)
                            print(f"Action {action['command']}: {action['status']}; "
                                  f"deltaX={action.get('deltaX')}, hits={hits}", flush=True)
                        actor = result["state"].get("actor") or {}
                        print(f"Observed: item={actor.get('item')}, hits={actor.get('hitCount')}, life={actor.get('life')}", flush=True)
                entry["tools"].append({"call_id": call_id, "result": result})
                model_result = result
                if "state" in result:
                    model_result = {**result, "state": multiplayer_model_state(result["state"]),
                                    "actions": [{k: v for k, v in action.items() if k not in ("state", "observationBefore")}
                                                for action in result.get("actions", [])]}
                messages.append({"role": "tool", "tool_call_id": call_id, "content": json.dumps(model_result, ensure_ascii=False)})
                if result.get("terminal"):
                    terminal = terminal or (tool_name, result)
                    continue
                if result.get("outcome") in ("interrupted", "unknown"):
                    report.update(outcome=result["outcome"], error=result["error"],
                                  summary=result["error"],
                                  interruption=result.get("interruption"),
                                  paused_reason=result.get("paused_reason"),
                                  resume=result.get("resume"), evidence=result.get("evidence"))
                    return
                if requested_recipe is not None:
                    skill_action = next((action for action in result.get("actions", [])
                                         if recipe_command(action["command"]) == requested_recipe and "skill" in action), None)
                    if skill_action is not None:
                        outcome = {"completed": "goal_succeeded", "interrupted": "interrupted"}.get(skill_action["status"], "failed")
                        report.update(outcome=outcome,
                                      summary=skill_action["reply"], skill=skill_action["skill"])
                        return
                if initial["woodAmount"] is not None:
                    collected = next((action["skill"] for action in result.get("actions", [])
                                      if wood_collection_quantity(action["command"]) == initial["woodAmount"]
                                      and "skill" in action), None)
                    if collected is not None:
                        outcome = {"succeeded": "goal_succeeded", "cancelled": "interrupted"}.get(collected["status"], "failed")
                        summary = f"本次实际收集 {collected['acquired']}/{collected['requested']} 个木材。{collected['reason']}"
                        report.update(outcome=outcome, summary=summary, skill=collected)
                        return
                if combat_trial and control.target_hit is not None:
                    hit = control.target_hit
                    target = "蓝史莱姆" if control.slime_trial else "傀儡"
                    summary = f"已用{COMBAT_WEAPONS[control.weapon]}命中{target}，造成 {hit['damage']} 点伤害"
                    report.update(hit=hit, summary=summary + "，退避尚未确认。")
                    if not control.slime_trial:
                        report.update(outcome="goal_succeeded", summary=summary + "，已停止出招。")
                        return
                    retreat = next((a for a in result.get("actions", []) if a["command"] == "/tpa retreat" and
                                    a["status"] == "completed"), None)
                    if retreat:
                        report.update(outcome="goal_succeeded", retreat=retreat["navigation"], summary=summary + "，已退避。")
                        return
                if combat_trial and control.target_hit is None and control.attack_attempts >= MAX_COMBAT_ATTACKS:
                    report.update(outcome="budget_exhausted", summary="已用完三次攻击尝试，未确认命中指定目标。")
                    return
            if terminal is not None:
                tool_name, result = terminal
                key = "plan" if tool_name == "submit_plan" else "skill"
                report.update(outcome=result["terminal"], **{key: result["data"]},
                              summary=result.get("description") or "服务器已返回本次技能终态。")
                if result.get("reasonCode"):
                    report["reasonCode"] = result["reasonCode"]
                return
    except INTERRUPTIONS as exc:
        if (initial["pickupItemType"] is not None or initial["planAuthorization"] is not None) and +                isinstance(exc, (OutcomeUnknown, Unreachable)):
            report.update(outcome="unknown", error=str(exc), summary=str(exc))
            return
        record = control.recover(exc)
        report.update(outcome="interrupted" if record["kind"] == "cancelled" else "unknown",
                      error=record["error"], summary=record["error"], interruption=record["kind"],
                      paused_reason=record["paused_reason"],
                      evidence=record["evidence"], resume=record["resume"])
        print(record["error"], flush=True)
    finally:
        # Preserve the actor and default respawn; only cancel active input.
        try:
            # Never let an old task's cleanup stop a newer task after a user cancellation.
            report["final_state"] = (control.state if report["outcome"] == "goal_succeeded" or
                                     initial["pickupItemType"] is not None or initial["planAuthorization"] is not None else
                                     observation(control.request("/tpa stop", control.revision)))
        except TaskInterrupted as exc:
            report["final_state"] = exc.state or control.state
        except RuntimeError as exc:
            report["stop_error"] = str(exc)
            print(f"Stop outcome unknown: {exc}", file=sys.stderr)


def validate_snapshot(state, agent_mode):
    """Reject a snapshot that does not come from the configured game role."""
    if agent_mode != SERVER_MODE or state.get("netMode") != SERVER_NET_MODE:
        raise RuntimeError(f"Snapshot does not match multiplayer server mode: netMode={state.get('netMode')}.")
    if state.get("agentMode") != SERVER_MODE or state.get("player") is not None:
        raise RuntimeError("Expected a multiplayer server snapshot without a human player.")
    if state.get("gameMenu"):
        raise RuntimeError("Enter a running world and spawn the AI first.")
    actor = state.get("actor")
    if not actor or actor.get("slot") is None:
        raise RuntimeError("The snapshot has no AI actor.")
    if actor.get("generation") is None:
        raise RuntimeError("The server snapshot has no actor generation.")


def probe(args, report):
    """Batch 1: read one server snapshot. No goal, no model, no game actions."""
    reply = mode_request(args.agent_mode)
    state = observation(reply)
    validate_snapshot(state, args.agent_mode)
    actor = state.get("actor") or {}
    summary = {
        "agentMode": args.agent_mode,
        "netMode": state.get("netMode"),
        "worldSession": state.get("worldSession"),
        "stopRevision": state.get("stopRevision"),
        "tick": state.get("tick"),
        "activity": state.get("activity"),
        "goalId": state.get("goalId"),
        "inputOwner": state.get("inputOwner"),
        "worldWork": reply["state"].get("worldWork"),
        "lastWorldWork": reply["state"].get("lastWorldWork"),
        "movement": actor.get("movement"),
        "navigation": actor.get("navigation"),
        "route": actor.get("route"),
        "decision": reply["state"].get("decision"),
        "player": state.get("player"),
        "hostOnline": reply.get("hostOnline"),
        "actor": {key: actor.get(key) for key in
                  ("slot", "generation", "active", "x", "y", "velocityX", "velocityY", "life", "dead",
                   "left", "right", "jumping", "usingItem", "attackSequence", "selectedSlot")},
    }
    if state.get("woodCollection"):
        summary["woodCollection"] = {key: state["woodCollection"].get(key)
                                     for key in ("id", "status", "requested", "acquired", "reason")}
    print("Probe: " + json.dumps(summary, ensure_ascii=False), flush=True)
    report.update(mode="probe", outcome="probe_ok", agent_mode=args.agent_mode, state=state, summary=summary)


def probe_conflicts(args):
    conflicts = []
    for name, flag in (("host", "--host"), ("goal", "--goal"), ("stop", "--stop"),
                       ("check_api", "--check-api")):
        if getattr(args, name, False):
            conflicts.append(flag)
    if getattr(args, "max_goals", 0):
        conflicts.append("--max-goals")
    if getattr(args, "goal_file", None):
        conflicts.append("--goal-file")
    return conflicts


def mode_usage_error(args):
    if args.agent_mode != "multiplayer_server":
        return "The single-player Agent bridge has been retired; use Host & Play."
    if any(getattr(args, name, None) for name in ("goal", "goal_file", "stop")):
        return "Submit and stop goals in-game through /tpamp goal or /tpamp stop."
    if getattr(args, "check_api", False):
        return "Use --check-api by itself." if getattr(args, "host", False) else None
    if not (args.probe or getattr(args, "host", False)):
        return "Use --probe, --host or --check-api."
    return None


def _report_data(value):
    if isinstance(value, dict):
        return {key: _report_data(item) for key, item in value.items()
                if key not in ("controllerToken", "hostSession")}
    if isinstance(value, list):
        return [_report_data(item) for item in value]
    return value


def _write_json(path, payload):
    temporary = path.with_suffix(".tmp")
    temporary.write_text(json.dumps(_report_data(payload), ensure_ascii=False), encoding="utf-8")
    temporary.replace(path)


def goal_ack(goal, status, reason=""):
    return pipe_exchange("goal-ack", context={"goalId": goal["id"], "hostSession": goal["hostSession"],
                                             "status": status, "reason": reason})


def goal_result(goal, status, summary="", turns=0):
    return pipe_exchange("goal-result", context={"goalId": goal["id"], "hostSession": goal["hostSession"],
                                                "status": status, "summary": summary, "turns": turns})


RESULT_STATUS = {"model_finished": "finished", "goal_succeeded": "succeeded", "task_unconfirmed": "unconfirmed",
                 "model_truncated": "unconfirmed", "budget_exhausted": "budget_exhausted",
                 "interrupted": "interrupted", "unknown": "unknown", "partial": "partial"}


def host_tick(args, report, seen):
    """Serve at most one posted goal; returns False when there is no pending server goal."""
    report.setdefault("goals", [])
    mode = "multiplayer_server"
    # Reconcile an uncertain acknowledgement even if the server already cleared unreadGoal.
    goal = getattr(args, "uncertain_ack", None)
    if goal is None:
        goal = pipe_exchange("host-poll", context={"hostSession": args.host_session}).get("goal")
    if goal is None:
        return False
    if goal["id"] in seen:
        goal_ack(goal, "duplicate", "This goal id was already handled.")
        return True
    text = goal["text"].strip()
    if not text or len(text) > GOAL_TEXT_LIMIT:
        goal_ack(goal, "rejected", f"Goal text must be 1-{GOAL_TEXT_LIMIT} characters.")
        return True
    if goal.get("agentMode") != mode:
        goal_ack(goal, "rejected", "Goal does not belong to this Agent mode.")
        return True
    # A failed read leaves the goal unclaimed for a later poll.
    current = observation(mode_request(mode, context={"goalId": goal["id"], "hostSession": goal.get("hostSession")}))
    args.uncertain_ack = None
    if current["gameMenu"] or current["netMode"] != SERVER_NET_MODE:
        goal_ack(goal, "rejected", "Enter a running world matching the Agent mode.")
        return True
    try:
        validate_snapshot(current, mode)
    except RuntimeError as exc:
        goal_ack(goal, "rejected", str(exc))
        return True
    identity = multiplayer_identity(current)
    if (not all(identity.values()) or goal.get("hostSession") != getattr(args, "host_session", None) or
            any(goal.get(key if key != "goalId" else "id") != value for key, value in identity.items())):
        goal_ack(goal, "stale", "The controller, host, goal or AI identity changed.")
        return True
    if current["paused"]:
        goal_ack(goal, "rejected", "The game is paused; resume it and post the goal again.")
        return True
    if goal.get("stopRevision") is not None and current["stopRevision"] != goal["stopRevision"]:
        goal_ack(goal, "stale", "A stop was issued after this goal was posted.")
        return True
    if not current.get("goalAcknowledged"):
        try:
            if not goal_ack(goal, "accepted").get("accepted"):
                return True
        except OutcomeUnknown:
            args.uncertain_ack = goal
            raise
    # The server exposes only one unread goal and rejects superseded identities.
    seen.clear()
    seen.add(goal["id"])
    entry = {"id": goal["id"], "text": text}
    report["goals"].append(entry)
    if len(report["goals"]) > 64:
        del report["goals"][:-64]
    goal_report = {}
    # Bind the task to the snapshot just checked: a stop after this point must invalidate it.
    expected = {"stopRevision": current["stopRevision"], **identity}
    try:
        run(SimpleNamespace(check_api=False, goal=text, max_turns=args.max_turns), goal_report, expected)
    except TaskInterrupted as exc:
        goal_report.update(outcome="interrupted", error=str(exc))
    except Exception as exc:  # one failed goal must not stop the host
        goal_report.update(outcome="failed", error=str(exc))
    outcome = goal_report.get("outcome")
    status = RESULT_STATUS.get(outcome, "failed")
    entry.update(outcome=outcome, status=status, error=goal_report.get("error"),
                 turns=len(goal_report.get("turns", [])))
    entry.update(initial_state=goal_report.get("initial_state"), final_state=goal_report.get("final_state"),
                 actions=[{key: action[key] for key in ("command", "status", "deltaX", "start_tick", "end_tick")
                           if key in action} for turn in goal_report.get("turns", [])
                          for tool in turn.get("tools", []) for action in tool["result"].get("actions", [])])
    goal_report.update(id=goal["id"], goal=text, status=status, agent_mode=mode)
    try:
        REPORT_DIR.mkdir(parents=True, exist_ok=True)
        goal_id = goal["id"] if re.fullmatch(r"[a-zA-Z0-9-]{1,64}", goal["id"]) else uuid.uuid4().hex
        path = REPORT_DIR / f"goal-{goal_id}.json"
        _write_json(path, goal_report)
        entry["reportFile"] = path.name
        print(f"Goal report: {path}", flush=True)
    except OSError as exc:
        entry["reportError"] = str(exc)
        print(f"Could not save goal report: {exc}", file=sys.stderr)
    detail = goal_report.get("summary") or goal_report.get("error", "")
    if status == "failed" and goal_report.get("error"):
        detail = goal_report["error"]
    # A result receipt is safe to retry, unlike a game action.
    for attempt in range(3):
        try:
            receipt = goal_result(goal, status, detail, entry["turns"])
            entry["resultConfirmed"] = bool(receipt.get("accepted") or receipt.get("recorded"))
            break
        except (Unreachable, OutcomeUnknown) as exc:
            if attempt == 2:
                entry.update(resultConfirmed=False, resultError=str(exc))
                print(f"Goal result delivery unconfirmed: {exc}", file=sys.stderr)
            else:
                time.sleep(0.2)
    return True


CHAT_PROMPT_FALLBACK = (
    "你是玩家在 Terraria 世界里的 AI 队友。用简短中文交流或提出建议，不执行任务。"
    "称自己为「我」，称当前玩家为「你」，谈共同的据点或行动用「我们」。"
    "若需实时信息，请让玩家查看 /tpamp status 或询问库存。"
    "玩家提出行动时，建议用 /tpamp goal 明确下达。"
)


def load_chat_prompt():
    path = ROOT / "agent/prompts/chat.md"
    try:
        text = path.read_text(encoding="utf-8").strip()
        if text:
            return text
    except OSError:
        pass
    return CHAT_PROMPT_FALLBACK


def build_chat_messages(pending):
    system = load_chat_prompt()
    ambient = pending.get("ambient")
    summary = ambient.get("summary") if isinstance(ambient, dict) else None
    if isinstance(summary, str) and summary.strip():
        system += f"\n\n## 当前环境观察（只读实况）\n{summary.strip()[:400]}"
    else:
        system += "\n\n当前未附带实时环境观察，不得声称看到了库存、位置、敌怪、历史行动或执行结果。"
    return [
        {"role": "system", "content": system},
        {"role": "user", "content": str(pending.get("text", ""))[:300]},
    ]


def conversation_tick(host_session):
    context = {"hostSession": host_session}
    pending = pipe_exchange("chat-poll", context=context).get("chat")
    if not pending:
        return
    summary = "模型正在处理任务，请稍后再聊。"
    if MODEL_REQUEST_SLOT.acquire(blocking=False):
        try:
            messages = build_chat_messages(pending)
            answer = chat(messages, max_tokens=160, timeout=12)["choices"][0]["message"]
            content = answer.get("content")
            summary = content.strip()[:300] if isinstance(content, str) and content.strip() else "暂时没有得到对话回复。"
        except Exception:
            summary = "对话模型暂时不可用。"
        finally:
            MODEL_REQUEST_SLOT.release()
    pipe_exchange("chat-result", context={**context, "chatId": pending["id"], "summary": summary})


def host(args, report, idle_polls=None, max_goals=0):
    report.update(mode="host", goals=[], outcome="host_stopped")
    args.host_session = uuid.uuid4().hex
    context = {"hostSession": args.host_session}
    stopping = threading.Event()

    online = False

    def heartbeat():
        nonlocal online
        try:
            accepted = pipe_exchange("host-heartbeat", context=context).get("accepted", False)
        except INTERRUPTIONS:
            if online:
                print("Host heartbeat lost; waiting to reconnect.", flush=True)
            online = False
            raise
        if accepted != online:
            print("Host heartbeat accepted." if accepted else "Host lease no longer belongs to this process.", flush=True)
        online = accepted
        return accepted

    try:
        if not heartbeat():
            raise RuntimeError("Another multiplayer Agent host is online.")
    except INTERRUPTIONS:
        pass  # The host can start from the menu and reconnect when the server starts.

    def keep_alive():
        while not stopping.wait(HEARTBEAT_SECONDS):
            try:
                heartbeat()
            except INTERRUPTIONS:
                pass

    beat_thread = threading.Thread(target=keep_alive, daemon=True)
    beat_thread.start()

    def converse():
        while not stopping.wait(1):
            try:
                conversation_tick(args.host_session)
            except INTERRUPTIONS:
                pass
            except (RuntimeError, OSError) as exc:
                print(f"Conversation bridge failed: {exc}", file=sys.stderr)

    chat_thread = threading.Thread(target=converse, daemon=True)
    chat_thread.start()
    seen = set()
    completed = 0
    idle = 0
    try:
        while True:
            try:
                previous = report["goals"][-1] if report["goals"] else None
                if host_tick(args, report, seen):
                    idle = 0
                    if report["goals"] and report["goals"][-1] is not previous:
                        completed += 1
                    if max_goals and completed >= max_goals:
                        break
                    continue
            except INTERRUPTIONS:
                pass
            idle += 1
            if idle_polls is not None and idle >= idle_polls:
                break
            stopping.wait(IDLE_POLL_SECONDS)
    finally:
        stopping.set()
        beat_thread.join(timeout=REQUEST_TIMEOUT)
        try:
            pipe_exchange("host-disconnect", context=context)
        except INTERRUPTIONS:
            pass
    return report


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--check-api", action="store_true")
    parser.add_argument("--stop", action="store_true")
    parser.add_argument("--goal")
    parser.add_argument("--goal-file")
    parser.add_argument("--max-turns", type=int, default=int(os.environ.get("TPA_AGENT_MAX_TURNS", "8")))
    parser.add_argument("--host", action="store_true")
    parser.add_argument("--max-goals", type=int, default=0)
    parser.add_argument("--agent-mode", choices=["multiplayer_server"], default="multiplayer_server")
    parser.add_argument("--probe", action="store_true")
    args = parser.parse_args()
    if not 1 <= args.max_turns <= 30:
        parser.error("--max-turns must be between 1 and 30")
    if args.probe:
        conflicts = probe_conflicts(args)
        if conflicts:
            parser.error("--probe cannot be combined with " + ", ".join(conflicts))
    usage_error = mode_usage_error(args)
    if usage_error:
        parser.error(usage_error)
    if not args.check_api:
        print(f"Agent pipe: {multiplayer_pipe()}", flush=True)
    report = {"outcome": "failed"}
    exit_code = 0
    try:
        if args.probe:
            probe(args, report)
        elif args.host:
            host(args, report, max_goals=args.max_goals)
        else:
            run(args, report)
        if report["outcome"] in ("budget_exhausted", "unknown"):
            exit_code = 1
    except (Exception, KeyboardInterrupt) as exc:
        report.update(outcome="failed", error=str(exc))
        print(f"Agent stopped: {exc}", file=sys.stderr)
        exit_code = 1
    directory = REPORT_DIR
    directory.mkdir(parents=True, exist_ok=True)
    path = directory / f"agent-{time.strftime('%Y%m%d-%H%M%S')}-{uuid.uuid4().hex[:6]}.json"
    _write_json(path, report)
    print(f"Report: {path}", flush=True)
    return exit_code


if __name__ == "__main__":
    sys.exit(main())
