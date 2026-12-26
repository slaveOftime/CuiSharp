#!/usr/bin/env python3
"""Check rendering, text input, clipboard, IME, touch tap, touch scroll and fling in headless Chrome, on a
Pages artifact or dev server.

Requires websocket-client (`python -m pip install websocket-client`). This test helper is not
copied to the published site.
"""

from __future__ import annotations

import argparse
import functools
import http.server
import json
import os
from pathlib import Path
import shutil
import socket
import subprocess
import sys
import tempfile
import threading
import time
import urllib.request

import websocket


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
    raise FileNotFoundError("Chrome was not found; install Chrome or set CHROME_PATH")


def get_json(url: str, timeout: float = 2.0):
    with urllib.request.urlopen(url, timeout=timeout) as response:
        return json.load(response)


def evaluate(ws, expression: str, command_id: int, deadline: float, errors: list[str]):
    command_id += 1
    ws.send(json.dumps({
        "id": command_id,
        "method": "Runtime.evaluate",
        "params": {"expression": expression, "returnByValue": True, "awaitPromise": True},
    }))

    while time.monotonic() < deadline:
        try:
            message = json.loads(ws.recv())
        except websocket.WebSocketTimeoutException:
            continue
        method = message.get("method")
        if method == "Runtime.exceptionThrown":
            details = message.get("params", {}).get("exceptionDetails", {})
            # The description carries the JS stack when the rejection is an Error; `text` alone
            # is often just "Uncaught (in promise)".
            description = details.get("exception", {}).get("description")
            errors.append(description or details.get("text", "browser JavaScript exception"))
        elif method == "Network.responseReceived":
            response = message["params"]["response"]
            if response["status"] >= 400:
                errors.append(f"HTTP {response['status']} for {response['url']}")
        elif method == "Runtime.consoleAPICalled":
            params = message.get("params", {})
            if params.get("type") == "error":
                args = params.get("args", [])
                errors.append(" ".join(arg.get("value", arg.get("description", "")) for arg in args))
        if message.get("id") == command_id:
            result = message.get("result", {}).get("result", {})
            if "exceptionDetails" in message.get("result", {}):
                details = message["result"]["exceptionDetails"]
                errors.append(details.get("text", "Runtime.evaluate failed"))
                return None, command_id
            return result.get("value"), command_id
    return None, command_id


class SiteHandler(http.server.SimpleHTTPRequestHandler):
    """Serve the published site with the types a module graph needs.

    `python -m http.server` asks the OS registry, and on Windows `.mjs` comes back as
    text/plain, which the browser refuses for a module script.
    """

    extensions_map = {
        **http.server.SimpleHTTPRequestHandler.extensions_map,
        "": "application/octet-stream",
        ".mjs": "text/javascript",
        ".js": "text/javascript",
        ".wasm": "application/wasm",
        ".json": "application/json",
    }

    def log_message(self, *args):  # a passing run must not print a request log
        pass


def run(site: Path | None, timeout_seconds: float, expect_renderer: str, url: str | None = None) -> str:
    server = None
    if site is not None:
        site = site.resolve()
        if not (site / "index.html").is_file():
            raise FileNotFoundError(f"No index.html in published site: {site}")
        server_port = free_port()
        url = f"http://127.0.0.1:{server_port}/"
        server = http.server.ThreadingHTTPServer(
            ("127.0.0.1", server_port), functools.partial(SiteHandler, directory=str(site)))
        threading.Thread(target=server.serve_forever, daemon=True).start()
    debug_port = free_port()
    browser = None
    ws = None
    profile = None
    errors: list[str] = []
    try:
        server_deadline = time.monotonic() + 15
        while time.monotonic() < server_deadline:
            try:
                with urllib.request.urlopen(url, timeout=1) as response:
                    if response.status == 200:
                        break
            except OSError:
                time.sleep(0.1)
        else:
            raise RuntimeError(f"the site did not return HTTP 200: {url}")

        profile = tempfile.mkdtemp(prefix="cui-wasm-smoke-")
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
        browser_deadline = time.monotonic() + 30
        while time.monotonic() < browser_deadline:
            if browser.poll() is not None:
                raise RuntimeError(f"Chrome exited during startup: {browser.returncode}")
            try:
                get_json(f"{debug_url}/json/version")
                break
            except OSError:
                time.sleep(0.1)
        else:
            raise RuntimeError("Chrome's DevTools endpoint did not start")

        pages = get_json(f"{debug_url}/json/list")
        page = next(item for item in pages if item.get("type") == "page")
        ws = websocket.create_connection(page["webSocketDebuggerUrl"], timeout=2, suppress_origin=True)
        next_id = 0

        def send(method: str, params: dict | None = None) -> None:
            nonlocal next_id
            next_id += 1
            ws.send(json.dumps({"id": next_id, "method": method, "params": params or {}}))

        def evaluate_json(expression: str, seconds: float = 10.0):
            nonlocal next_id
            value, next_id = evaluate(ws, expression, next_id, time.monotonic() + seconds, errors)
            if errors:
                raise RuntimeError("browser error: " + " | ".join(errors[-5:]))
            if value is None:
                raise TimeoutError(f"browser evaluate timed out: {expression[:80]}")
            return value

        def verify_touch():
            # A phone viewport makes the gallery's overview taller than the screen and uses
            # real touch pointers, which have no hover: the regressions this guards are
            # pointerup/pointerleave clearing CUI's hover before release, a small finger roll
            # during a tap being treated as a scroll, and a vertical swipe starting on a
            # control dragging or clicking it instead of scrolling the view.
            send("Emulation.setDeviceMetricsOverride", {
                "width": 393, "height": 851, "deviceScaleFactor": 2.75, "mobile": True,
            })
            send("Emulation.setTouchEmulationEnabled", {"enabled": True, "maxTouchPoints": 5})

            def touch(kind: str, points: list[dict]):
                send("Input.dispatchTouchEvent", {"type": kind, "touchPoints": points})

            def point(x: float, y: float) -> list[dict]:
                return [{"x": x, "y": y, "id": 1, "radiusX": 5, "radiusY": 5, "force": 1}]

            def swipe(x: float, y: float) -> None:
                touch("touchStart", point(x, y))
                time.sleep(0.06)
                for i in range(1, 7):
                    touch("touchMove", point(x, y - 30 * i))
                    time.sleep(0.025)
                time.sleep(0.02)
                touch("touchEnd", [])

            def overview_bounds():
                return json.loads(evaluate_json("""
                (async () => {
                  const host = window.__cui?.host;
                  if (!host) throw new Error('debug host is not exposed');
                  const wait = ms => new Promise(resolve => setTimeout(resolve, ms));
                  host.Navigate('?page=0');
                  const rect = document.querySelector('#surface').getBoundingClientRect();
                  host.PointerMove(rect.width / 2, rect.height / 2);
                  await wait(80);
                  host.Scroll(100, 0);
                  await wait(700);
                  return JSON.stringify({ rect: { left: rect.left, top: rect.top, width: rect.width, height: rect.height },
                    bounds: Array.from(host.WidgetBounds('Browse components')) });
                })()
                """))

            theme = json.loads(evaluate_json(
                "JSON.stringify({ background: getComputedStyle(document.documentElement)"
                ".getPropertyValue('--cui-background').trim(), "
                "meta: document.querySelector('meta[name=\"theme-color\"]')?.content ?? '' })"))
            if theme["background"] == "#171717" or theme["meta"] != theme["background"]:
                raise RuntimeError(f"the page surround did not adopt the app background: {theme}")

            state = overview_bounds()
            rect, bounds = state["rect"], state["bounds"]
            if bounds[2] <= 0:
                return False   # a site without the gallery's overview, such as a scaffolded app
            if bounds[1] < 0 or bounds[1] + bounds[3] > rect["height"]:
                raise RuntimeError(f"the overview button is not visible for the touch check: {bounds}")
            x = rect["left"] + bounds[0] + bounds[2] / 2
            y = rect["top"] + bounds[1] + bounds[3] / 2
            touch("touchStart", point(x, y))
            time.sleep(0.05)
            # A short vertical finger roll: well inside a tap, but enough to look like a
            # scroll if the slop is tighter than the platform's own tap threshold.
            touch("touchMove", point(x, y + 7))
            time.sleep(0.04)
            touch("touchEnd", [])
            opened = False
            end = time.monotonic() + 5
            while time.monotonic() < end:
                if json.loads(evaluate_json("JSON.stringify(Array.from(window.__cui.host.WidgetBounds('Small')))"))[2] > 0:
                    opened = True
                    break
                time.sleep(0.1)
            if not opened:
                raise RuntimeError("a touch tap on Browse components with a small finger roll did not open the Buttons page")

            state = overview_bounds()
            rect, before = state["rect"], state["bounds"]
            x1 = rect["left"] + before[0] + before[2] / 2
            y1 = rect["top"] + before[1] + before[3] / 2
            swipe(x1, y1)
            time.sleep(0.3)
            released = json.loads(evaluate_json("JSON.stringify(Array.from(window.__cui.host.WidgetBounds('Browse components')))"))
            time.sleep(0.55)
            after = json.loads(evaluate_json("JSON.stringify(Array.from(window.__cui.host.WidgetBounds('Browse components')))"))
            if after[1] > released[1] - 20:
                raise RuntimeError(
                    f"a quick touch swipe did not keep scrolling after release: released={released} after={after}")
            if after[1] > before[1] - 100:
                raise RuntimeError(f"a touch swipe from the overview button did not scroll: before={before} after={after}")
            deadline = time.monotonic() + 4.0
            stable = None
            last = after
            stopped = False
            while time.monotonic() < deadline:
                time.sleep(0.15)
                current = json.loads(evaluate_json("JSON.stringify(Array.from(window.__cui.host.WidgetBounds('Browse components')))"))
                if abs(current[1] - last[1]) < 0.75:
                    if stable is None:
                        stable = time.monotonic()
                    if time.monotonic() - stable >= 0.45:
                        stopped = True
                        break
                else:
                    stable = None
                last = current
            if not stopped:
                raise RuntimeError(f"the touch fling did not slow to rest: after={after} last={last}")
            if json.loads(evaluate_json("JSON.stringify(Array.from(window.__cui.host.WidgetBounds('Small')))"))[2] > 0:
                raise RuntimeError("a touch swipe starting on a button clicked it instead of scrolling")

            # Losing window focus has to stop a coasting view instead of resuming it later.
            state = overview_bounds()
            rect, before = state["rect"], state["bounds"]
            x1 = rect["left"] + before[0] + before[2] / 2
            y1 = rect["top"] + before[1] + before[3] / 2
            swipe(x1, y1)
            evaluate_json("window.dispatchEvent(new Event('blur')); true")
            time.sleep(0.3)
            focused = json.loads(evaluate_json("JSON.stringify(Array.from(window.__cui.host.WidgetBounds('Browse components')))"))
            time.sleep(0.55)
            left = json.loads(evaluate_json("JSON.stringify(Array.from(window.__cui.host.WidgetBounds('Browse components')))"))
            if abs(left[1] - focused[1]) > 4:
                raise RuntimeError(f"a touch fling kept moving after window blur: focused={focused} left={left}")

            # The Data display table scrolls sideways on a phone. Locking that area and swiping must
            # shift a large part of the canvas, not just select a row under the finger.
            probe = json.loads(evaluate_json("""
            (async () => {
              const host = window.__cui.host;
              const wait = ms => new Promise(resolve => setTimeout(resolve, ms));
              host.Navigate('?page=7');
              await wait(500);
              const hit = [];
              for (let y = 40; y < 780; y += 8) {
                if (host.TouchScrollBegin(260, y, -10, 0)) { hit.push(y); host.TouchScrollEnd(); }
              }
              return JSON.stringify({ hit, people: Array.from(host.WidgetBounds('people')) });
            })()
            """))
            if not probe["hit"]:
                raise RuntimeError(f"no horizontal scroll area found on Data display: {probe}")
            hy = probe["hit"][0]
            evaluate_json("""(() => {
              const c = document.querySelector('#surface');
              if (c.getContext('2d')) window.__beforePixels = c.getContext('2d').getImageData(0, 0, c.width, c.height).data;
              else {
                const gl = c.getContext('webgl2');
                const d = new Uint8Array(c.width * c.height * 4);
                gl.readPixels(0, 0, c.width, c.height, gl.RGBA, gl.UNSIGNED_BYTE, d);
                window.__beforePixels = d;
              }
              return 1;
            })()""")
            start_x = 340
            touch("touchStart", point(start_x, hy))
            time.sleep(0.05)
            for i in range(1, 7):
                touch("touchMove", point(start_x - 30 * i, hy))
                time.sleep(0.02)
            touch("touchEnd", [])
            time.sleep(0.5)
            diff = json.loads(evaluate_json("""(() => {
              const c = document.querySelector('#surface');
              let d;
              if (c.getContext('2d')) d = c.getContext('2d').getImageData(0, 0, c.width, c.height).data;
              else {
                const gl = c.getContext('webgl2');
                d = new Uint8Array(c.width * c.height * 4);
                gl.readPixels(0, 0, c.width, c.height, gl.RGBA, gl.UNSIGNED_BYTE, d);
              }
              const b = window.__beforePixels;
              let changed = 0;
              for (let i = 0; i < d.length; i += 4) {
                if (Math.abs(d[i] - b[i]) + Math.abs(d[i + 1] - b[i + 1]) + Math.abs(d[i + 2] - b[i + 2]) > 30) {
                  changed++;
                }
              }
              return JSON.stringify({ changed });
            })()"""))
            if diff["changed"] < 20000:
                raise RuntimeError(f"a horizontal swipe on the table did not scroll it: probe={probe} diff={diff}")
            return True

        send("Runtime.enable")
        send("Page.enable")
        send("Network.enable")
        url += ("&" if "?" in url else "?") + "smoke=1&debug=1"
        if expect_renderer == "2d":
            url += "&renderer=software"
        send("Page.navigate", {"url": url})

        expression = """(() => {
          const canvas = document.querySelector('#surface');
          const status = document.querySelector('#status')?.textContent ?? '';
          const kind = document.documentElement.dataset.renderer;
          if (!kind || !canvas || !canvas.width || !canvas.height) return JSON.stringify({status, nonBackground: 0});
          let data;
          if (kind === '2d') data = canvas.getContext('2d').getImageData(0, 0, canvas.width, canvas.height).data;
          else {
            const gl = canvas.getContext('webgl2');
            if (!gl) return JSON.stringify({status, nonBackground: -1, error: 'no webgl2 context'});
            data = new Uint8Array(canvas.width * canvas.height * 4);
            gl.readPixels(0, 0, canvas.width, canvas.height, gl.RGBA, gl.UNSIGNED_BYTE, data);
          }
          let nonBackground = 0;
          for (let i = 0; i < data.length; i += 32) {
            if (data[i] !== 248 || data[i + 1] !== 248 || data[i + 2] !== 248) nonBackground++;
          }
          return JSON.stringify({status, width: canvas.width, height: canvas.height, nonBackground, renderer: kind});
        })()"""

        deadline = time.monotonic() + timeout_seconds
        latest = None
        while time.monotonic() < deadline:
            latest, next_id = evaluate(ws, expression, next_id, min(deadline, time.monotonic() + 3), errors)
            if latest:
                try:
                    result = json.loads(latest)
                except json.JSONDecodeError:
                    result = {}
                status = result.get("status", "")
                if "BROWSER-SMOKE-FAIL" in status or "startup failed" in status:
                    raise RuntimeError(status)
                if "BROWSER-SMOKE-OK" in status and not errors:
                    if result.get("nonBackground", 0) < 1000:
                        raise RuntimeError(f"smoke marker reported but canvas was blank: {result}")
                    # The marker only proves a frame was drawn and input arrived; without this
                    # the test would pass on the software fallback while the GPU path was
                    # broken, which is the one thing it cannot notice from the pixels.
                    renderer = result.get("renderer", "")
                    if renderer != expect_renderer:
                        raise RuntimeError(
                            f"the page rendered with {renderer!r}, expected {expect_renderer!r}: {result}"
                        )
                    touch = " touch=ok" if verify_touch() else ""
                    print(
                        "BROWSER-WASM-SMOKE PASS "
                        f"{result.get('width')}x{result.get('height')} "
                        f"renderer={renderer} "
                        f"nonBackgroundSamples={result.get('nonBackground')}{touch}"
                    )
                    return renderer
            if errors:
                raise RuntimeError("browser error: " + " | ".join(errors[-5:]))
            time.sleep(0.15)
        else:
            raise TimeoutError(f"browser smoke did not complete; last DOM result: {latest!r}")
    finally:
        if ws is not None:
            try:
                ws.send(json.dumps({"id": 999999, "method": "Browser.close", "params": {}}))
                ws.close()
            except Exception:
                pass
        if browser is not None:
            try:
                browser.wait(timeout=8)
            except subprocess.TimeoutExpired:
                browser.terminate()
                try:
                    browser.wait(timeout=5)
                except subprocess.TimeoutExpired:
                    browser.kill()
        if server is not None:
            server.shutdown()
            server.server_close()
        if profile is not None:
            shutil.rmtree(profile, ignore_errors=True)


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    source = parser.add_mutually_exclusive_group(required=True)
    source.add_argument("site", nargs="?", type=Path, help="the published wwwroot directory")
    source.add_argument("--url", help="an already running gallery, e.g. http://localhost:5000/")
    parser.add_argument("--timeout", type=float, default=45)
    parser.add_argument(
        "--renderer",
        choices=["webgl2", "2d"],
        default="webgl2",
        help="the renderer the page must report having used (default: webgl2, the page's default)",
    )
    args = parser.parse_args()
    try:
        run(args.site, args.timeout, args.renderer, args.url)
        return 0
    except Exception as error:
        print(f"BROWSER-WASM-SMOKE FAIL: {error}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
