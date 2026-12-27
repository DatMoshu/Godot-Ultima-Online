#!/usr/bin/env python3
"""A stand-in for Ollama with prepared answers, for screen captures of the AI panel.

No model runs: a question picks its answer by a word in it, and the answer streams in small pieces
over the same /api/tags and /api/chat an Ollama server has. Anything shown with it is a stub.

    python tools/ai_hub/stub_ollama.py [--port 0] [--delay 0.02]

It prints "listening URL" once it is up. Port 0 takes a free one.
"""

from __future__ import annotations

import argparse
import json
import sys
import time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

CHEST = """Here is a chest that locks itself and fills again after 30 minutes.

```csharp
using System;
using Server.Items;

namespace Server.Custom;

[Flippable(0xE41, 0xE40)]
public class RefillingChest : LockableContainer
{
    private static readonly TimeSpan Refill = TimeSpan.FromMinutes(30);

    [Constructible]
    public RefillingChest() : base(0xE41)
    {
        Name = "a treasure chest";
        Movable = false;
        Fill();
    }

    private void Fill()
    {
        // Gold first, then one random gem.
        DropItem(new Gold(Utility.RandomMinMax(200, 400)));
        DropItem(Loot.RandomGem());
        LockLevel = RequiredSkill = 60;
        Locked = true;
    }
}
```

**Where it goes**

1. Save it as `Projects/UOContent/Custom/RefillingChest.cs`.
2. Build the shard and restart it.
3. In the game, type `[add RefillingChest`.

The timer is still missing: start one in `OnItemRemoved` when the chest is empty.
"""

BACKPACK = """This is the **backpack**, static `0x0E75`.

| Property | Value |
|---|---|
| Layer | 21 (backpack) |
| Weight | 3 stones |
| Flags | Container, Wearable |

- *Container* lets it hold items and opens gump `0x003C`.
- *Wearable* lets a mobile carry it on its layer.

Every new character gets one, so a shard rarely places it by hand.
"""

LONG = "\n\n".join(
    f"### {name}\n\n{text}" for name, text in [
        ("Coldvein", "A mining town above the snow line. Its people say the mountain hums before a cave-in, and they have never been wrong."),
        ("The Lantern's Rest", "The inn keeps one lantern lit for miners still underground. The keeper has not slept through a night in nine years."),
        ("Ashhammer Smithy", "Three generations at one anvil. The oldest hammer hangs on the wall and nobody is allowed to say why."),
        ("The Deep Ledger", "A bank cut into the rock. Its vault door was once the gate of a mine that no longer appears on any map."),
        ("Sister Maren's House", "The healer takes payment in stories. She writes each one down and gives it back when it is needed."),
    ]) + "\n"


def answer(text: str) -> str:
    low = text.lower()
    if "chest" in low:
        return CHEST
    if "backpack" in low or "item" in low:
        return BACKPACK
    return LONG


class Handler(BaseHTTPRequestHandler):
    delay = 0.02

    def log_message(self, *args) -> None:
        pass

    def do_GET(self) -> None:
        self.reply(json.dumps({"models": [{"name": "stub-large:8b"}, {"name": "stub-small:1b"}]}))

    def reply(self, body: str) -> None:
        raw = body.encode()
        self.send_response(200)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(raw)))
        self.end_headers()
        self.wfile.write(raw)

    def do_POST(self) -> None:
        body = json.loads(self.rfile.read(int(self.headers.get("Content-Length", 0))))
        messages = body["messages"]
        question = next(m["content"] for m in reversed(messages) if m["role"] == "user")
        self.send_response(200)
        self.send_header("Content-Type", "application/x-ndjson")
        self.end_headers()

        def line(message: dict, done: bool = False) -> None:
            self.wfile.write((json.dumps({"message": message, "done": done}) + "\n").encode())
            self.wfile.flush()

        try:
            if body.get("tools") and "backpack" in question.lower() and messages[-1]["role"] != "tool":
                line({"role": "assistant", "thinking": "The selected item is a static. The editor's index knows its name and flags."})
                line({"role": "assistant", "content": "", "tool_calls": [
                    {"function": {"name": "search", "arguments": {"query": "backpack"}}}]})
                line({"role": "assistant", "content": ""}, True)
                return
            text = answer(question)
            for i in range(0, len(text), 6):
                line({"role": "assistant", "content": text[i:i + 6]})
                time.sleep(self.delay)
            line({"role": "assistant", "content": ""}, True)
        except OSError:
            pass  # The panel pressed Stop.


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--port", type=int, default=0)
    ap.add_argument("--delay", type=float, default=0.02, help="seconds between pieces of an answer")
    args = ap.parse_args()
    Handler.delay = args.delay
    server = ThreadingHTTPServer(("127.0.0.1", args.port), Handler)
    print(f"listening http://127.0.0.1:{server.server_port}", flush=True)
    server.serve_forever()
    return 0


if __name__ == "__main__":
    sys.exit(main())
