"""Windows desktop comparison. Run in an interactive session with psutil and pywin32."""
import argparse
import csv
import os
from pathlib import Path
from statistics import median
import subprocess
import tempfile
import time

import psutil
import win32gui
import win32process


def main_window(pid):
    sizes = []

    def collect(handle, _):
        if (win32process.GetWindowThreadProcessId(handle)[1] == pid
                and win32gui.IsWindowVisible(handle) and not win32gui.GetWindow(handle, 4)):
            x, y, right, bottom = win32gui.GetWindowRect(handle)
            if right - x >= 600 and bottom - y >= 400:
                sizes.append((right - x, bottom - y))
        return True

    win32gui.EnumWindows(collect, None)
    return max(sizes, default=None)


def sample(root):
    private = rss = cpu = count = 0
    for proc in [root] + root.children(recursive=True):
        try:
            mem, ticks = proc.memory_info(), proc.cpu_times()
        except psutil.NoSuchProcess:
            continue
        private += mem.private
        rss += mem.rss
        cpu += ticks.user + ticks.system
        count += 1
    return private / 2**20, rss / 2**20, cpu, count


def measure(label, exe, folder, run):
    profile = folder / "electron"
    args = [str(exe), f"--user-data-dir={profile}" if label == "Desktop48" else "--benchmark-home"]
    env = dict(os.environ, TEMP=str(folder), TMP=str(folder))
    # Both products must show their main window for this measurement.
    start = time.perf_counter()
    child = subprocess.Popen(args, env=env, cwd=exe.parent)
    root = psutil.Process(child.pid)
    try:
        while not (size := main_window(child.pid)):
            if child.poll() is not None or time.perf_counter() - start > 7:
                raise RuntimeError(f"{label} did not show a main window within 7 seconds")
            time.sleep(.01)
        shown = time.perf_counter() - start
        samples = []
        for second in range(8, 13):
            time.sleep(max(0, start + second - time.perf_counter()))
            samples.append(sample(root))
        if label == "Desktop48":
            if not (profile / "app-config.json").is_file() or not (profile / "database.json").is_file():
                raise RuntimeError("Electron profile not found")
        elif not any(folder.glob("ADesktop48-bench-*/settings.json")):
            raise RuntimeError("Avalonia profile not found")
        private, rss, _, count = map(median, zip(*samples))
        return dict(build=label, run=run, window_ms=round(shown * 1000, 1), width=size[0], height=size[1],
                    private_MiB=round(private, 2), working_set_MiB=round(rss, 2), processes=count,
                    cpu_s_at_12=round(samples[-1][2], 3))
    finally:
        # Only processes created for this round. Never close other copies by executable name.
        if root.is_running():
            tree = root.children(recursive=True) + [root]
            for proc in reversed(tree):
                try:
                    proc.kill()
                except psutil.NoSuchProcess:
                    pass
            psutil.wait_procs(tree, timeout=4)
        child.wait(timeout=5)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("original", type=Path)
    parser.add_argument("optimized", type=Path)
    parser.add_argument("--runs", type=int, default=5)
    parser.add_argument("--out", type=Path, default=Path(".build/desktop.csv"))
    args = parser.parse_args()
    targets = [("Desktop48", args.original.resolve(strict=True)), ("ADesktop48", args.optimized.resolve(strict=True))]
    args.out.parent.mkdir(parents=True, exist_ok=True)
    with args.out.open("x", newline="", encoding="utf-8") as stream:
        for run in range(args.runs + 1):
            for label, exe in targets[::(-1 if run % 2 else 1)]:
                with tempfile.TemporaryDirectory(prefix="desktop48-") as folder:
                    row = measure(label, exe, Path(folder), run)
                print(row, flush=True)
                if not stream.tell():
                    writer = csv.DictWriter(stream, fieldnames=list(row))
                    writer.writeheader()
                writer.writerow(row)
                stream.flush()
                time.sleep(1)


if __name__ == "__main__":
    main()
