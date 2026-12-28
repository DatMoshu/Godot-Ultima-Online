#!/usr/bin/env python3
"""What the machine is doing on Linux, read from /proc and /sys (the benchmark's ``other_load.deck``).

The processor load that is not this run's own (all of /proc/stat less the run's process tree), the graphics
card's busy percent, power and battery, the governor and the hottest processor temperature. A run on a
handheld starts on mains power, with little other load and a cool processor, or says what it started without.
"""

from __future__ import annotations

import os
import subprocess
import threading
import time
from pathlib import Path

PROC = Path("/proc")
SYS = Path("/sys")

# What a run waits for before it starts, and for how long.
LOAD_LIMIT = 15.0
TEMP_LIMIT = 60.0
# A quiet run sees other programs at 20 % for a moment; a build beside it at 70 to 90 %.
DISTURBED_CPU = 40.0
WAIT_S = 180.0

# Other game or editor programs are named in the result (their names only).
OTHER_ENGINES = ("godot", "guo", "uoeras", "centred", "client.exe", "orionuo")

# Sensors that report the processor. A chip with graphics built in (the Steam Deck) has no processor-only one:
# its graphics and ACPI sensors stand for it.
CPU_SENSORS = ("k10temp", "coretemp", "zenpower")
APU_SENSORS = ("amdgpu", "acpitz")


def _read(path: Path) -> str | None:
    try:
        return path.read_text(encoding="utf-8", errors="replace").strip()
    except OSError:
        return None


def _number(path: Path) -> float | None:
    text = _read(path)
    try:
        return float(text) if text else None
    except ValueError:
        return None


def cpu_jiffies(proc: Path = PROC) -> tuple[int, int]:
    """(busy, total) processor time of all cores so far, from the first line of /proc/stat."""
    fields = (_read(proc / "stat") or "cpu").split("\n", 1)[0].split()
    # user nice system idle iowait irq softirq steal; guest time is inside user already.
    values = ([int(v) for v in fields[1:9]] + [0] * 8)[:8]
    total = sum(values)
    return total - values[3] - values[4], total


def processes(proc: Path = PROC) -> dict[int, tuple[str, int, int]]:
    """pid -> (name, parent pid, processor time with that of its reaped children) from /proc/<pid>/stat."""
    out = {}
    for entry in proc.iterdir():
        if not entry.name.isdigit():
            continue
        text = _read(entry / "stat")
        if not text:
            continue
        # The name is in brackets and may hold spaces; the fields after it start with the state.
        name, rest = text[text.find("(") + 1:text.rfind(")")], text[text.rfind(")") + 2:].split()
        out[int(entry.name)] = (name, int(rest[1]), sum(int(v) for v in rest[11:15]))  # utime stime cutime cstime
    return out


def tree(table: dict, root: int) -> set[int]:
    """root and every process it started, directly or not."""
    children: dict[int, list[int]] = {}
    for pid, (_, parent, _) in table.items():
        children.setdefault(parent, []).append(pid)
    found, todo = set(), [root]
    while todo:
        pid = todo.pop()
        if pid not in found:
            found.add(pid)
            todo.extend(children.get(pid, []))
    return found


def snapshot(own_root: int, proc: Path = PROC) -> dict:
    """One reading: the whole machine's processor time, this run's own, and the other engines running."""
    table = processes(proc)
    own = tree(table, own_root)
    busy, total = cpu_jiffies(proc)
    engines = sorted(n.lower() for pid, (n, _, _) in table.items() if pid not in own and n.lower().startswith(OTHER_ENGINES))
    return {"busy": busy, "total": total, "own": sum(t for pid, (_, _, t) in table.items() if pid in own),
            "pids": own, "engines": engines}


def other_percent(before: dict, after: dict) -> float | None:
    """The processor's load between two readings that was not this run's, in percent of all cores."""
    total = after["total"] - before["total"]
    if total <= 0:
        return None
    other = (after["busy"] - before["busy"]) - (after["own"] - before["own"])
    return round(100 * max(0, other) / total, 1)


def gpu_busy(sys_root: Path = SYS) -> float | None:
    for card in sorted((sys_root / "class" / "drm").glob("card*")):
        value = _number(card / "device" / "gpu_busy_percent")
        if value is not None:
            return value
    return None


def gpu_memory_mb(sys_root: Path = SYS) -> float | None:
    for card in sorted((sys_root / "class" / "drm").glob("card*")):
        value = _number(card / "device" / "mem_info_vram_used")
        if value is not None:
            return round(value / 1048576, 1)
    return None


def driver_version() -> str | None:
    """The graphics driver, as vulkaninfo names it (Godot has no version for it on Linux)."""
    try:
        r = subprocess.run(["vulkaninfo", "--summary"], capture_output=True, text=True, timeout=20)
    except (OSError, subprocess.SubprocessError):
        return None
    found = dict(line.strip().split(" = ", 1) for line in r.stdout.splitlines()
                 if line.strip().startswith(("driverName", "driverInfo")) and " = " in line)
    found = {key.strip(): value.strip() for key, value in found.items()}
    return " ".join(found[k] for k in ("driverName", "driverInfo") if k in found) or None


def temperature(sys_root: Path = SYS) -> tuple[float | None, list[str]]:
    """The hottest processor temperature in degrees C, and the sensors it came from."""
    sensors: dict[str, float] = {}
    for hwmon in sorted((sys_root / "class" / "hwmon").glob("*")):
        name = _read(hwmon / "name")
        temps = [v / 1000 for p in hwmon.glob("temp*_input") if (v := _number(p)) is not None]
        if name and temps:
            sensors[name] = max(*temps, sensors.get(name, -273.0))
    for group in (CPU_SENSORS, APU_SENSORS):
        used = [n for n in group if n in sensors]
        if used:
            return round(max(sensors[n] for n in used), 1), used
    return None, []


def cpu_mhz(sys_root: Path = SYS) -> float | None:
    """The processor's clock now, the mean of its cores, in MHz: a handheld that warms up clocks itself down."""
    cores = sorted((sys_root / "devices" / "system" / "cpu").glob("cpu[0-9]*/cpufreq/scaling_cur_freq"))
    khz = [v for p in cores if (v := _number(p)) is not None]
    return round(sum(khz) / len(khz) / 1000) if khz else None


def state(sys_root: Path = SYS) -> dict:
    """Power, battery, governor, graphics card and temperature, now."""
    out: dict = {"mains": None, "battery_percent": None, "battery_status": None}
    for supply in sorted((sys_root / "class" / "power_supply").glob("*")):
        kind = _read(supply / "type")
        if kind == "Mains":
            out["mains"] = bool(out["mains"]) or _read(supply / "online") == "1"
        elif kind == "Battery" and out["battery_percent"] is None:
            out["battery_percent"] = _number(supply / "capacity")
            out["battery_status"] = _read(supply / "status")
    temp, sensors = temperature(sys_root)
    out.update(governor=_read(sys_root / "devices" / "system" / "cpu" / "cpu0" / "cpufreq" / "scaling_governor"),
               gpu_busy_percent=gpu_busy(sys_root), cpu_temp_c=temp, temp_sensors=sensors, cpu_mhz=cpu_mhz(sys_root))
    return out


def not_met(now: dict, load: float | None) -> list[str]:
    """Why a run should not start yet; a value that cannot be read does not hold it back."""
    why = []
    if now.get("mains") is False:
        why.append("on battery")
    if load is not None and load >= LOAD_LIMIT:
        why.append(f"other load {load}%")
    if now.get("cpu_temp_c") is not None and now["cpu_temp_c"] >= TEMP_LIMIT:
        why.append(f"processor at {now['cpu_temp_c']} C")
    return why


def wait_quiet(max_wait: float = WAIT_S, window: float = 3.0, proc: Path = PROC, sys_root: Path = SYS,
               sleep=time.sleep, clock=time.monotonic) -> dict:
    """Waits for mains power, little other load and a cool processor, at most max_wait seconds. Returns what it saw last."""
    began = clock()
    own = os.getpid()
    while True:
        first = snapshot(own, proc)
        sleep(window)
        load = other_percent(first, snapshot(own, proc))
        now = state(sys_root)
        why = not_met(now, load)
        waited = clock() - began
        if not why or waited >= max_wait:
            return {**now, "cpu_before": load, "waited_s": round(waited, 1), "started_without": why}


class Sampler(threading.Thread):
    """Once a second: the processor load that is not this run's, the graphics card's, and other engines."""

    def __init__(self, own_root: int, interval: float = 1.0):
        super().__init__(daemon=True)
        self.own_root, self.interval = own_root, interval
        self.stop = threading.Event()
        self.other_cpu: list[float] = []
        self.gpu: list[float] = []
        self.mhz: list[float] = []
        self.engines: set[str] = set()
        self.own: set[int] = {own_root}

    def run(self) -> None:
        before = snapshot(self.own_root)
        while not self.stop.wait(self.interval):
            after = snapshot(self.own_root)
            load = other_percent(before, after)
            if load is not None:
                self.other_cpu.append(load)
            busy = gpu_busy()
            if busy is not None:
                self.gpu.append(busy)
            clock = cpu_mhz()
            if clock is not None:
                self.mhz.append(clock)
            self.engines.update(after["engines"])
            self.own.update(after["pids"])
            before = after

    def summary(self) -> dict:
        mean = lambda v: round(sum(v) / len(v), 1) if v else None  # noqa: E731
        return {"cpu_during": mean(self.other_cpu), "cpu_during_max": max(self.other_cpu, default=None),
                "gpu_during_total": mean(self.gpu), "cpu_mhz_during": mean(self.mhz), "cpu_mhz_during_min": min(self.mhz, default=None),
                "other_engines_seen": sorted(self.engines)}
