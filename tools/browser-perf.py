#!/usr/bin/env python3
"""Measure what a published browser gallery costs per frame, in headless Chrome.

The page reports a `BROWSER-FRAME-PERF` line to the console every 180 frames when it is
opened with `?perf`: the mean, p50 and p95 of the time a frame took to build and present,
and the same for the interval between animation frames. This collects those lines and
prints the median of them, which is what docs/PERFORMANCE.md records.

A headless browser is not a desktop: `--disable-gpu` makes WebGL run on SwiftShader, so
`--renderer webgl2` measures a software GL implementation inside a software browser. The
line this tool prints names the renderer the page actually used, because that is the part
of the number a reader has to know.

Requires websocket-client (`python -m pip install websocket-client`).

Python rather than a file-based C# tool, deliberately: the repo's scripts prefer C#, but this one
drives Chrome over the same DevTools protocol as tools/test-browser-smoke.py and serves the site
the same way, and `HttpListener` on Windows needs a URL reservation an unprivileged run does not
have. Keeping the two browser tools in one language keeps one harness.

Examples:
    python tools/browser-perf.py artifacts/pages
    python tools/browser-perf.py artifacts/pages --renderer software --reports 5
    python tools/browser-perf.py --url http://localhost:5080/
"""

from __future__ import annotations

import argparse
import functools
import http.server
import json
import math
import os
from pathlib import Path
import shutil
import socket
import statistics
import subprocess
import tempfile
import threading
import time
import urllib.request

import websocket

PERF_PREFIX = "BROWSER-FRAME-PERF"


def free_port() -> int:
    with socket.socket() as sock:
        sock.bind(("127.0.0.1", 0))
        return int(sock.getsockname()[1])


def chrome_executable() -> str:
    candidates = [
        os.environ.get("CHROME_PATH"),
        shutil.which("chrome"),
        shutil.which("chrome.exe"),
        str(Path(os.environ.get("ProgramFiles", r"C:\Program Files")) / "Google/Chrome/Application/chrome.exe"),
        str(Path(os.environ.get("ProgramFiles(x86)", r"C:\Program Files (x86)")) / "Google/Chrome/Application/chrome.exe"),
    ]
    for candidate in candidates:
        if candidate and Path(candidate).is_file():
            return candidate
    raise FileNotFoundError("Chrome not found: set CHROME_PATH or install Google Chrome")


def get_json(url: str, timeout: float = 2.0):
    with urllib.request.urlopen(url, timeout=timeout) as response:
        return json.load(response)


class SiteHandler(http.server.SimpleHTTPRequestHandler):
    """Serve a published site with the types a module graph needs (`.mjs` is not text/plain)."""

    extensions_map = {
        **http.server.SimpleHTTPRequestHandler.extensions_map,
        "": "application/octet-stream",
        ".mjs": "text/javascript",
        ".js": "text/javascript",
        ".wasm": "application/wasm",
        ".json": "application/json",
    }

    def log_message(self, *args):  # a measuring run must not print a request log
        pass


def parse_perf(text: str) -> dict[str, float] | None:
    if PERF_PREFIX not in text:
        return None
    values: dict[str, float] = {}
    for token in text.split():
        if "=" in token:
            name, _, raw = token.partition("=")
            try:
                values[name] = float(raw.removesuffix("ms"))
            except ValueError:
                continue
    return values if "mean" in values else None


def collect(site: Path | None, url: str | None, renderer: str, reports: int, timeout: float, page: int | None):
    server = None
    if site is not None:
        site = site.resolve()
        if not (site / "index.html").is_file():
            raise FileNotFoundError(f"No index.html in published site: {site}")
        port = free_port()
        url = f"http://127.0.0.1:{port}/"
        server = http.server.ThreadingHTTPServer(
            ("127.0.0.1", port), functools.partial(SiteHandler, directory=str(site)))
        threading.Thread(target=server.serve_forever, daemon=True).start()

    query = "?perf" if renderer == "webgl2" else "?perf&renderer=software"
    if page is not None:
        query += f"&page={page}"
    target = url + query
    debug_port = free_port()
    profile = tempfile.mkdtemp(prefix="cui-browser-perf-")
    browser = None
    ws = None
    samples: list[dict[str, float]] = []
    renderers: set[str] = set()
    try:
        deadline = time.monotonic() + 20
        while time.monotonic() < deadline:
            try:
                with urllib.request.urlopen(url, timeout=1) as response:
                    if response.status == 200:
                        break
            except OSError:
                time.sleep(0.1)
        else:
            raise RuntimeError(f"the site did not return HTTP 200: {url}")

        browser = subprocess.Popen(
            [
                chrome_executable(),
                "--headless=new",
                "--disable-gpu",
                "--no-first-run",
                "--no-default-browser-check",
                f"--user-data-dir={profile}",
                f"--remote-debugging-port={debug_port}",
                "--remote-allow-origins=*",
                "--window-size=1280,900",
                "about:blank",
            ],
            stdout=subprocess.DEVNULL,
            stderr=subprocess.DEVNULL,
        )

        debug_url = f"http://127.0.0.1:{debug_port}"
        deadline = time.monotonic() + 30
        while time.monotonic() < deadline:
            if browser.poll() is not None:
                raise RuntimeError(f"Chrome exited during startup: {browser.returncode}")
            try:
                get_json(f"{debug_url}/json/version")
                break
            except OSError:
                time.sleep(0.1)
        else:
            raise RuntimeError("Chrome's DevTools endpoint did not start")

        page = next(item for item in get_json(f"{debug_url}/json/list") if item.get("type") == "page")
        ws = websocket.create_connection(page["webSocketDebuggerUrl"], timeout=2, suppress_origin=True)
        command_id = 1
        ws.send(json.dumps({"id": command_id, "method": "Runtime.enable", "params": {}}))
        ws.send(json.dumps({"id": command_id + 1, "method": "Page.enable", "params": {}}))
        ws.send(json.dumps({
            "id": command_id + 2,
            "method": "Page.navigate",
            "params": {"url": target},
        }))

        deadline = time.monotonic() + timeout
        while time.monotonic() < deadline and len(samples) < reports:
            try:
                message = json.loads(ws.recv())
            except websocket.WebSocketTimeoutException:
                continue
            method = message.get("method")
            if method == "Runtime.consoleAPICalled":
                params = message.get("params", {})
                text = " ".join(
                    str(arg.get("value", arg.get("description", ""))) for arg in params.get("args", []))
                perf = parse_perf(text)
                if perf is not None:
                    samples.append(perf)
                elif "renderer" in text.lower():
                    renderers.add(text.strip())
            elif method == "Runtime.exceptionThrown":
                details = message.get("params", {}).get("exceptionDetails", {})
                description = details.get("exception", {}).get("description") or details.get("text")
                raise RuntimeError(f"browser JavaScript exception: {description}")
        return samples, renderers
    finally:
        if ws is not None:
            ws.close()
        if browser is not None:
            browser.terminate()
            try:
                browser.wait(timeout=10)
            except subprocess.TimeoutExpired:
                browser.kill()
        if server is not None:
            server.shutdown()
        shutil.rmtree(profile, ignore_errors=True)


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    source = parser.add_mutually_exclusive_group(required=True)
    source.add_argument("site", nargs="?", type=Path, help="the published site directory")
    source.add_argument("--url", help="an already running gallery, e.g. http://localhost:5080/")
    parser.add_argument(
        "--renderer",
        choices=["webgl2", "software"],
        default="webgl2",
        help="which renderer to measure (default: webgl2, the page's default)",
    )
    parser.add_argument("--reports", type=int, default=3, help="how many 180-frame reports to keep (default 3)")
    parser.add_argument(
        "--warmup",
        type=int,
        default=1,
        help="reports to discard before keeping any: the module compiles and the first pages are "
             "cold, and on this machine a warm-up report reads up to a third lower than a settled one "
             "(default 1)",
    )
    parser.add_argument(
        "--page",
        type=int,
        help="which gallery page to open and measure (the site opens on 0, Overview)",
    )
    parser.add_argument("--timeout", type=float, default=120, help="seconds to wait for the reports")
    args = parser.parse_args()
    if args.reports < 1 or args.warmup < 0 or args.timeout <= 0 or (args.page is not None and args.page < 0):
        parser.error("reports and timeout must be positive; warmup and page must be non-negative")

    samples, renderers = collect(
        args.site, args.url, args.renderer, args.reports + args.warmup, args.timeout, args.page)
    required = args.reports + args.warmup
    if len(samples) != required:
        print(f"BROWSER-PERF FAIL: {len(samples)} report(s), expected {required} including warm-up", flush=True)
        return 1
    fields = {"n", "mean", "cost-p50", "cost-p95", "raf-p50", "raf-p95"}
    if any(not fields.issubset(sample) or sample["n"] != 180 or
           any(not math.isfinite(sample[field]) or sample[field] < 0 for field in fields)
           for sample in samples):
        print("BROWSER-PERF FAIL: incomplete or non-finite frame report", flush=True)
        return 1
    discarded = samples[:args.warmup]
    samples = samples[args.warmup:]
    if not samples:
        print(f"BROWSER-PERF FAIL: no {PERF_PREFIX} line arrived", flush=True)
        return 1

    def median(name: str) -> float:
        values = [sample[name] for sample in samples if name in sample]
        return statistics.median(values) if values else float("nan")

    frames = int(samples[0].get("n", 0))
    cost_p50, cost_p95 = median("cost-p50"), median("cost-p95")
    raf_p50, raf_p95 = median("raf-p50"), median("raf-p95")
    page = f" page={args.page}" if args.page is not None else ""
    print(
        f"BROWSER-PERF renderer={args.renderer}{page} reports={len(samples)} frames={frames} "
        f"mean={median('mean'):.2f}ms cost-p50={cost_p50:.2f}ms cost-p95={cost_p95:.2f}ms "
        f"raf-p50={raf_p50:.2f}ms raf-p95={raf_p95:.2f}ms",
        flush=True,
    )
    if discarded:
        print(
            f"warm-up: {len(discarded)} report(s) discarded, mean "
            + ", ".join(f"{sample['mean']:.2f}ms" for sample in discarded),
            flush=True,
        )
    for line in sorted(renderers):
        print(f"page: {line}", flush=True)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
