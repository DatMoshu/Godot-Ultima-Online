"""The fake ACP agent's framing: initialize, session/new, prompt with streamed updates, permission, cancel."""
import json
import os
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

AGENT = Path(__file__).resolve().parent / "fake_acp_agent.py"


class Agent:
    def __init__(self, *flags, env=None):
        child_env = {**os.environ, **(env or {})}
        self.p = subprocess.Popen([sys.executable, str(AGENT), *flags], stdin=subprocess.PIPE,
                                  stdout=subprocess.PIPE, text=True, encoding="utf-8", env=child_env)

    def send(self, **msg):
        self.p.stdin.write(json.dumps({"jsonrpc": "2.0", **msg}) + "\n")
        self.p.stdin.flush()

    def read(self):
        while True:
            line = self.p.stdout.readline()
            if not line:
                return None
            try:
                return json.loads(line)
            except json.JSONDecodeError:
                continue  # the banner

    def close(self):
        self.p.kill()
        self.p.wait()
        self.p.stdin.close()
        self.p.stdout.close()


class FakeAgentTests(unittest.TestCase):
    def start(self, *flags, env=None):
        a = Agent(*flags, env=env)
        self.addCleanup(a.close)
        return a

    def handshake(self, a):
        a.send(id=1, method="initialize", params={"protocolVersion": 1})
        self.assertEqual(a.read()["result"]["protocolVersion"], 1)
        a.send(id=2, method="session/new", params={"cwd": ".", "mcpServers": []})
        return a.read()["result"]["sessionId"]

    def test_prompt_streams_then_ends(self):
        a = self.start("--banner")
        sid = self.handshake(a)
        a.send(id=3, method="session/prompt", params={"sessionId": sid, "prompt": [{"type": "text", "text": "hello there"}]})
        text, kinds = "", []
        while True:
            m = a.read()
            if m.get("id") == 3:
                self.assertEqual(m["result"]["stopReason"], "end_turn")
                break
            u = m["params"]["update"]
            kinds.append(u["sessionUpdate"])
            if u["sessionUpdate"] == "agent_message_chunk":
                text += u["content"]["text"]
        self.assertEqual(text, "echo: hello there")
        self.assertIn("tool_call", kinds)

    def test_permission_round_trip(self):
        a = self.start()
        sid = self.handshake(a)
        a.send(id=3, method="session/prompt", params={"sessionId": sid, "prompt": [{"type": "text", "text": "permission please"}]})
        while True:
            m = a.read()
            if m.get("method") == "session/request_permission":
                a.send(id=m["id"], result={"outcome": {"outcome": "selected", "optionId": "allow-once"}})
            elif m.get("id") == 3:
                break
            elif m["params"]["update"]["sessionUpdate"] == "agent_message_chunk":
                self.assertIn("selected allow-once", m["params"]["update"]["content"]["text"])

    def test_cancel_ends_slow_turn(self):
        a = self.start()
        sid = self.handshake(a)
        a.send(id=3, method="session/prompt", params={"sessionId": sid, "prompt": [{"type": "text", "text": "slow one"}]})
        a.read()
        a.send(method="session/cancel", params={"sessionId": sid})
        self.assertEqual(a.read()["result"]["stopReason"], "cancelled")

    def test_unknown_method_is_an_error(self):
        a = self.start()
        a.send(id=9, method="fs/nonsense", params={})
        self.assertEqual(a.read()["error"]["code"], -32601)

    def test_models_and_legacy_models_selection(self):
        for flag, method, key in (
            ("--models", "session/set_config_option", "value"),
            ("--legacy-models", "session/set_model", "modelId"),
        ):
            a = self.start(flag)
            sid = self.handshake(a)
            a.send(id=3, method="session/prompt", params={"sessionId": sid, "prompt": [{"type": "text", "text": "too early"}]})
            self.assertEqual(a.read()["error"]["code"], -32602)
            params = {"sessionId": sid, key: "second"}
            if flag == "--models":
                params["configId"] = "engine"
            a.send(id=4, method=method, params=params)
            self.assertNotIn("error", a.read())
            a.send(id=5, method="session/prompt", params={"sessionId": sid, "prompt": [{"type": "text", "text": "now ok"}]})
            while True:
                m = a.read()
                if m.get("id") == 5:
                    self.assertEqual(m["result"]["stopReason"], "end_turn")
                    break

    def test_auth_and_cwd_tracking(self):
        a = self.start("--auth")
        a.send(id=1, method="initialize", params={"protocolVersion": 1})
        self.assertEqual(a.read()["result"]["authMethods"][0]["id"], "oauth-personal")
        a.send(id=2, method="session/new", params={"cwd": "/scratch/one", "mcpServers": []})
        self.assertEqual(a.read()["error"]["code"], -32000)
        a.send(id=3, method="authenticate", params={"methodId": "oauth-personal"})
        self.assertNotIn("error", a.read())
        a.send(id=4, method="session/new", params={"cwd": "/scratch/one", "mcpServers": []})
        res = a.read()["result"]
        self.assertEqual(res["cwd"], "/scratch/one")
        self.assertEqual(res["cwds"], ["/scratch/one", "/scratch/one"])

    def test_permission_cancelled_outcome(self):
        a = self.start()
        sid = self.handshake(a)
        a.send(id=3, method="session/prompt", params={"sessionId": sid, "prompt": [{"type": "text", "text": "permission please"}]})
        saw_cancelled = False
        while True:
            m = a.read()
            if m.get("method") == "session/request_permission":
                a.send(id=m["id"], result={"outcome": {"outcome": "cancelled"}})
            elif m.get("id") == 3:
                break
            elif m["params"]["update"]["sessionUpdate"] == "agent_message_chunk":
                if "permission outcome: cancelled" in m["params"]["update"]["content"]["text"]:
                    saw_cancelled = True
        self.assertTrue(saw_cancelled)

    def test_marker_env_writes_file(self):
        with tempfile.TemporaryDirectory() as td:
            marker = Path(td) / "spawned.marker"
            a = self.start(env={"FAKE_ACP_MARKER": str(marker)})
            self.handshake(a)
            self.assertTrue(marker.is_file())


if __name__ == "__main__":
    unittest.main()
