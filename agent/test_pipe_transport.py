"""Offline .NET/Python Windows named-pipe integration, without tModLoader."""
import os
import json
from multiprocessing.connection import Client
from pathlib import Path
import subprocess
import tempfile
import time
import unittest
from unittest.mock import patch
import uuid

import run as agent


@unittest.skipUnless(os.name == "nt" and os.environ.get("TPA_PIPE_SMOKE_DLL"),
                     "requires the built Windows pipe self-check (TPA_PIPE_SMOKE_DLL)")
class WindowsPipeTests(unittest.TestCase):
    def test_interoperable_status_lease_and_queued_action_deadline(self):
        with tempfile.TemporaryDirectory(dir=Path(os.environ.get("TPA_TEST_MAILBOX", "."))) as directory, \
                patch.object(agent, "BRIDGE_DIR", Path(directory)):
            server = subprocess.Popen(["dotnet", os.environ["TPA_PIPE_SMOKE_DLL"], "--pipe-smoke", directory])
            try:
                deadline = time.monotonic() + 5
                while True:
                    try:
                        status = agent.pipe_exchange("status")
                        break
                    except agent.Unreachable:
                        if time.monotonic() >= deadline:
                            raise
                        time.sleep(0.025)
                self.assertEqual(status["statusText"], "联机快照")
                first = {"hostSession": uuid.uuid4().hex}
                second = {"hostSession": uuid.uuid4().hex}
                self.assertTrue(agent.pipe_exchange("host-heartbeat", context=first)["accepted"])
                self.assertFalse(agent.pipe_exchange("host-heartbeat", context=second)["accepted"])
                self.assertEqual(agent.pipe_exchange("test-action", context=first)["actions"], 1)
                self.assertTrue(agent.pipe_exchange("pause-dispatch")["accepted"])
                with patch.object(agent, "REQUEST_TIMEOUT", 0.2), self.assertRaises(agent.OutcomeUnknown):
                    agent.pipe_exchange("test-action", context=first)
                self.assertEqual(agent.pipe_exchange("status")["actions"], 1)
                expired = {"id": uuid.uuid4().hex, "command": "test-action",
                           **first, "deadlineMs": int(time.time() * 1000) - 1}
                with Client(agent.multiplayer_pipe(), family="AF_PIPE") as connection:
                    connection.send_bytes(json.dumps(expired).encode("utf-8"))
                    self.assertTrue(connection.poll(2))
                    response = json.loads(connection.recv_bytes())
                with self.assertRaises(agent.Unreachable) as caught:
                    agent.checked_reply(response, expired["id"])
                self.assertFalse(caught.exception.executed)
                self.assertEqual(agent.pipe_exchange("status")["actions"], 1)
                agent.pipe_exchange("host-disconnect", context=first)
                self.assertTrue(agent.pipe_exchange("host-heartbeat", context=second)["accepted"])
                self.assertFalse(agent.pipe_exchange("test-action", context=first)["accepted"])
                self.assertEqual(agent.pipe_exchange("test-action", context=second)["actions"], 2)
            finally:
                server.terminate()
                server.wait(timeout=5)
