"""Проверка Translator API на вымышленных диалогах. Запускать из корня репозитория."""

from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
from pathlib import Path
import runpy
import secrets
import subprocess
from threading import Event, Lock
from time import monotonic


def load_counters():
    """Можно переводить и без доступных счётчиков Windows и NVIDIA."""
    try:
        counters = runpy.run_path(str(Path(__file__).with_name("bench_load.py")))
        return counters["Load"], counters["gpu"]()
    except (OSError, AttributeError, RuntimeError):
        return None, None


def service_pid():
    query = r"""
    Get-CimInstance Win32_Process -Filter "Name='chrome.exe'" |
        Where-Object { $_.CommandLine -match '--utility-sub-type=\S*translat' } |
        Select-Object -ExpandProperty ProcessId
    """
    try:
        ids = subprocess.check_output(
            ["powershell.exe", "-NoProfile", "-NonInteractive", "-Command", query],
            creationflags=subprocess.CREATE_NO_WINDOW, timeout=8,
        ).split()
        if len(ids) == 1 and ids[0].isdigit():
            return int(ids[0])
    except (OSError, subprocess.SubprocessError):
        pass
    return None


def page():
    data = Path("docs/research/LST-30_dialogues.json").read_text(encoding="utf-8")
    rows = [{k: row[k] for k in ("id", "source", "before")} for row in json.loads(data)]
    template = Path(__file__).with_suffix(".html").read_text(encoding="utf-8")
    return template.replace("/*SCENES*/[]", json.dumps(rows).replace("<", "\\u003c")).encode()


class Benchmark:
    def __init__(self):
        self.html = page()
        self.path = "/" + secrets.token_urlsafe(24) + "/"
        self.finished = Event()
        self.lock = Lock()
        self.counter, self.baseline = load_counters()
        self.active = None
        self.loads = {}
        self.pid = None

    def stop(self):
        if self.active:
            counter, mode, start = self.active
            self.active = None
            try:
                self.loads[mode] = dict(counter.stop(), seconds=monotonic() - start)
            except (OSError, RuntimeError):
                print("Нет данных о нагрузке", mode)

    def update(self, action, data):
        self.stop()
        if action == "ready":
            self.loads.clear()
            self.pid = service_pid() if self.counter else None
            print("Переводчик готов. Измерение нагрузки", bool(self.pid))
        elif action == "start" and self.pid:
            try:
                self.active = self.counter(self.pid).start(), data["mode"], monotonic()
            except (OSError, RuntimeError):
                self.pid = None
        elif action == "result":
            data.update(load=self.loads, before=self.baseline)
            path = Path("artifacts/chrome-31/raw.json")
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_text(json.dumps(data, ensure_ascii=False, indent=2), encoding="utf-8")
            print(path)


class Handler(BaseHTTPRequestHandler):
    def log_message(self, *args):
        pass

    def do_GET(self):
        run = self.server.run
        if self.headers.get("Host") != self.server.host or self.path != run.path:
            self.send_error(404)
            return
        self.send_response(200)
        self.send_header("Content-Type", "text/html; charset=utf-8")
        self.send_header("Content-Security-Policy", "default-src 'none'; script-src 'unsafe-inline'; "
                         "style-src 'unsafe-inline'; connect-src 'self'; frame-ancestors 'none'")
        self.send_header("Cache-Control", "no-store")
        self.send_header("Content-Length", str(len(run.html)))
        self.end_headers()
        self.wfile.write(run.html)

    def do_POST(self):
        run = self.server.run
        action = self.path.removeprefix(run.path)
        if (self.headers.get("Host") != self.server.host
                or self.headers.get("Origin") != "http://" + self.server.host
                or not self.path.startswith(run.path)
                or action not in ("ready", "start", "stop", "result")):
            self.send_error(403)
            return
        try:
            size = int(self.headers.get("Content-Length", "0"))
            if not 0 < size <= 512_000:
                raise ValueError()
            data = json.loads(self.rfile.read(size))
            if not isinstance(data, dict):
                raise ValueError()
            with run.lock:
                run.update(action, data)
        except (ValueError, KeyError):
            self.send_error(400)
            return
        self.send_response(204)
        self.end_headers()
        if action == "result":
            run.finished.set()


if __name__ == "__main__":
    with ThreadingHTTPServer(("127.0.0.1", 0), Handler) as server:
        server.run = Benchmark()
        server.host = "127.0.0.1:" + str(server.server_port)
        server.timeout = 1
        print("http://" + server.host + server.run.path, flush=True)
        deadline = monotonic() + 600
        try:
            while not server.run.finished.is_set() and monotonic() < deadline:
                server.handle_request()
        finally:
            with server.run.lock:
                server.run.stop()
