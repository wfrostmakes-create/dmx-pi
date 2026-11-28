#!/usr/bin/env python3
import argparse
import glob
import json
import logging
import os
import posixpath
from pathlib import Path
import re
import subprocess
import sys
import threading
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer


DEFAULT_CONFIG = {
    "port": "COM3" if os.name == "nt" else "/dev/ttyUSB0",
    "protocol": "both",
    "artnet_universe": 0,
    "sacn_universe": 1,
    "fps": 30,
}
MAX_REQUEST_SIZE = 16384


PAGE = """<!doctype html>
<html lang="en">
<head>
  <meta charset="utf-8">
  <meta name="viewport" content="width=device-width, initial-scale=1">
  <title>Pi DMX Bridge Setup</title>
  <style>
    :root { color-scheme: light dark; font: 16px system-ui, sans-serif; }
    body { max-width: 720px; margin: 2rem auto; padding: 0 1rem; }
    h1 { margin-bottom: .3rem; }
    .note, #status { padding: .8rem 1rem; border-radius: .5rem; background: #8882; }
    .note { border-left: 4px solid #d99000; }
    form { display: grid; grid-template-columns: 1fr 1fr; gap: 1rem; margin: 1.5rem 0; }
    label { display: grid; gap: .35rem; }
    input, select, button { font: inherit; padding: .55rem; }
    .actions { display: flex; gap: .75rem; margin-bottom: 1rem; }
    #error { color: #d33; white-space: pre-wrap; }
    @media (max-width: 560px) { form { grid-template-columns: 1fr; } }
  </style>
</head>
<body>
  <h1>Pi DMX Bridge</h1>
  <p>Configure the USB-DMX output and start or stop the network receiver.</p>
  <p class="note"><strong>Trusted network only:</strong> this page has no password. Anyone who can reach it can change settings and control the DMX bridge. Do not expose port 8080 to the internet.</p>
  <form id="settings">
    <label>USB serial device
      <input id="port" name="port" list="devices" required placeholder="/dev/ttyUSB0">
      <datalist id="devices"></datalist>
    </label>
    <label>Network protocol
      <select id="protocol" name="protocol">
        <option value="both">Art-Net and sACN</option>
        <option value="artnet">Art-Net only</option>
        <option value="sacn">sACN only</option>
      </select>
    </label>
    <label>Art-Net universe / Port-Address (0-32767)
      <input id="artnet_universe" name="artnet_universe" type="number" min="0" max="32767" required>
    </label>
    <label>sACN universe (1-63999)
      <input id="sacn_universe" name="sacn_universe" type="number" min="1" max="63999" required>
    </label>
    <label>DMX refresh rate (1-44 fps)
      <input id="fps" name="fps" type="number" min="1" max="44" step="1" required>
    </label>
  </form>
  <div class="actions">
    <button id="save" type="button">Save settings</button>
    <button id="start" type="button">Save and start</button>
    <button id="stop" type="button">Stop receiver</button>
  </div>
  <p id="status" role="status">Loading status…</p>
  <p id="error" role="alert"></p>
  <script>
    const form = document.getElementById("settings");
    const statusBox = document.getElementById("status");
    const errorBox = document.getElementById("error");
    const fields = ["port", "protocol", "artnet_universe", "sacn_universe", "fps"];

    function settings() {
      return {
        port: document.getElementById("port").value,
        protocol: document.getElementById("protocol").value,
        artnet_universe: Number(document.getElementById("artnet_universe").value),
        sacn_universe: Number(document.getElementById("sacn_universe").value),
        fps: Number(document.getElementById("fps").value)
      };
    }

    function applyStatus(data) {
      for (const name of fields) {
        const element = document.getElementById(name);
        if (document.activeElement !== element && data.config[name] !== undefined)
          element.value = data.config[name];
      }
      const options = document.getElementById("devices");
      options.replaceChildren(...data.available_ports.map(port => new Option(port, port)));
      statusBox.textContent = data.running
        ? `Receiver running: ${data.config.protocol}, USB ${data.config.port}, ${data.config.fps} fps`
        : "Receiver stopped";
      errorBox.textContent = data.error || "";
      document.getElementById("start").disabled = data.running;
      document.getElementById("stop").disabled = !data.running;
    }

    async function request(path, body) {
      errorBox.textContent = "";
      const response = await fetch(path, {
        method: body === undefined ? "GET" : "POST",
        headers: body === undefined ? {} : { "Content-Type": "application/json" },
        body: body === undefined ? undefined : JSON.stringify(body)
      });
      const data = await response.json();
      if (!response.ok)
        throw new Error(data.error || `Request failed (${response.status})`);
      applyStatus(data);
    }

    document.getElementById("save").addEventListener("click", async () => {
      if (!form.reportValidity()) return;
      try { await request("/api/config", settings()); }
      catch (error) { errorBox.textContent = error.message; }
    });
    document.getElementById("start").addEventListener("click", async () => {
      if (!form.reportValidity()) return;
      try { await request("/api/start", settings()); }
      catch (error) { errorBox.textContent = error.message; }
    });
    document.getElementById("stop").addEventListener("click", async () => {
      try { await request("/api/stop", {}); }
      catch (error) { errorBox.textContent = error.message; }
    });

    request("/api/status").catch(error => { errorBox.textContent = error.message; });
    window.setInterval(() => request("/api/status").catch(error => { errorBox.textContent = error.message; }), 2000);
  </script>
</body>
</html>
"""


def normalize_config(values):
    config = {**DEFAULT_CONFIG, **values}
    port = config["port"]
    if not isinstance(port, str):
        raise ValueError("USB serial device must be a COM port or a path under /dev.")
    if os.name == "nt":
        if re.fullmatch(r"COM[1-9][0-9]*", port, re.IGNORECASE) is None:
            raise ValueError("USB serial device must be a Windows COM port, such as COM3.")
    elif not port.startswith("/dev/") or posixpath.normpath(port) != port:
        raise ValueError("USB serial device must be a path under /dev, such as /dev/ttyUSB0.")
    if config["protocol"] not in ("artnet", "sacn", "both"):
        raise ValueError("Protocol must be artnet, sacn, or both.")

    artnet_universe = config["artnet_universe"]
    sacn_universe = config["sacn_universe"]
    fps = config["fps"]
    if type(artnet_universe) is not int or not 0 <= artnet_universe <= 32767:
        raise ValueError("Art-Net universe must be an integer from 0 through 32767.")
    if type(sacn_universe) is not int or not 1 <= sacn_universe <= 63999:
        raise ValueError("sACN universe must be an integer from 1 through 63999.")
    if type(fps) is not int or not 1 <= fps <= 44:
        raise ValueError("Refresh rate must be an integer from 1 through 44.")

    return {
        "port": port,
        "protocol": config["protocol"],
        "artnet_universe": artnet_universe,
        "sacn_universe": sacn_universe,
        "fps": fps,
    }


def available_serial_ports():
    if os.name == "nt":
        try:
            from serial.tools import list_ports
        except ImportError:
            return []
        return sorted(port.device for port in list_ports.comports())

    paths = set()
    for pattern in (
        "/dev/serial/by-id/*",
        "/dev/ttyUSB*",
        "/dev/ttyACM*",
    ):
        paths.update(glob.glob(pattern))
    return sorted(paths)


class BridgeManager:
    def __init__(self, config_path=None, receiver_script=None):
        config_root = Path.home() / ".config" / "dmx-pi"
        self.config_path = Path(config_path) if config_path else config_root / "web-config.json"
        self.log_path = self.config_path.with_suffix(".log")
        self.receiver_script = Path(receiver_script) if receiver_script else Path(__file__).with_name("dmx_bridge.py")
        self._lock = threading.Lock()
        self._process = None
        self._last_error = ""
        self._config = self._load_config()

    def _load_config(self):
        if not self.config_path.exists():
            return dict(DEFAULT_CONFIG)
        try:
            data = json.loads(self.config_path.read_text(encoding="utf-8"))
        except (OSError, json.JSONDecodeError) as exc:
            raise RuntimeError(f"Cannot read saved setup at {self.config_path}: {exc}") from exc
        if not isinstance(data, dict):
            raise RuntimeError(f"Saved setup at {self.config_path} must contain a JSON object.")
        try:
            return normalize_config(data)
        except ValueError as exc:
            raise RuntimeError(f"Saved setup at {self.config_path} is invalid: {exc}") from exc

    def save_config(self, values):
        config = normalize_config(values)
        with self._lock:
            if self._process is not None and self._process.poll() is None:
                raise RuntimeError("Stop the DMX receiver before changing saved settings.")
            self._config = config
            self.config_path.parent.mkdir(parents=True, exist_ok=True)
            temporary_path = self.config_path.with_suffix(".tmp")
            temporary_path.write_text(json.dumps(config, indent=2) + "\n", encoding="utf-8")
            os.replace(temporary_path, self.config_path)
            return self._status_locked()

    def start(self, values):
        config = normalize_config(values)
        with self._lock:
            if self._process is not None and self._process.poll() is None:
                raise RuntimeError("The DMX receiver is already running.")
            self._config = config
            self.config_path.parent.mkdir(parents=True, exist_ok=True)
            temporary_path = self.config_path.with_suffix(".tmp")
            temporary_path.write_text(json.dumps(config, indent=2) + "\n", encoding="utf-8")
            os.replace(temporary_path, self.config_path)

            command = [
                sys.executable,
                str(self.receiver_script),
                "--port", config["port"],
                "--protocol", config["protocol"],
                "--artnet-universe", str(config["artnet_universe"]),
                "--sacn-universe", str(config["sacn_universe"]),
                "--fps", str(config["fps"]),
            ]
            process_options = {} if os.name == "nt" else {"start_new_session": True}
            try:
                with self.log_path.open("ab") as log_file:
                    self._process = subprocess.Popen(
                        command,
                        stdin=subprocess.DEVNULL,
                        stdout=log_file,
                        stderr=subprocess.STDOUT,
                        **process_options,
                    )
            except OSError as exc:
                self._last_error = f"Could not start the receiver: {exc}"
                raise RuntimeError(self._last_error) from exc
            self._last_error = ""
            return self._status_locked()

    def stop(self):
        with self._lock:
            process = self._process
            was_running = process is not None and process.poll() is None
            if was_running:
                process.terminate()
                try:
                    process.wait(timeout=5)
                except subprocess.TimeoutExpired:
                    process.kill()
                    process.wait(timeout=5)
            elif process is not None and process.returncode:
                self._last_error = f"Receiver exited with code {process.returncode}. See {self.log_path} for details."
            self._process = None
            return self._status_locked()

    def status(self):
        with self._lock:
            return self._status_locked()

    def _status_locked(self):
        running = self._process is not None and self._process.poll() is None
        error = self._last_error
        if self._process is not None and not running and self._process.returncode:
            error = f"Receiver exited with code {self._process.returncode}. See {self.log_path} for details."
        return {
            "running": running,
            "config": dict(self._config),
            "available_ports": available_serial_ports(),
            "error": error,
        }


class SetupServer(ThreadingHTTPServer):
    daemon_threads = True
    allow_reuse_address = True

    def __init__(self, address, manager):
        self.manager = manager
        super().__init__(address, SetupHandler)


class SetupHandler(BaseHTTPRequestHandler):
    server_version = "PiDMXSetup/1.0"

    def do_GET(self):
        if self.path == "/":
            self._send_bytes(200, PAGE.encode("utf-8"), "text/html; charset=utf-8")
        elif self.path == "/api/status":
            self._send_json(200, self.server.manager.status())
        else:
            self._send_json(404, {"error": "Not found."})

    def do_POST(self):
        host = self.headers.get("Host", "")
        origin = self.headers.get("Origin")
        if origin is not None and origin != f"http://{host}":
            self._send_json(403, {"error": "Cross-origin setup requests are not allowed."})
            return

        try:
            body = self._read_json()
            if self.path == "/api/config":
                result = self.server.manager.save_config(body)
            elif self.path == "/api/start":
                result = self.server.manager.start(body)
            elif self.path == "/api/stop":
                result = self.server.manager.stop()
            else:
                self._send_json(404, {"error": "Not found."})
                return
            self._send_json(200, result)
        except ValueError as exc:
            self._send_json(400, {"error": str(exc)})
        except RuntimeError as exc:
            self._send_json(409, {"error": str(exc)})
        except OSError as exc:
            logging.exception("Setup request failed")
            self._send_json(500, {"error": f"Setup operation failed: {exc}"})

    def log_message(self, format_string, *args):
        logging.info("%s - %s", self.address_string(), format_string % args)

    def _read_json(self):
        try:
            length = int(self.headers.get("Content-Length", "0"))
        except ValueError as exc:
            raise ValueError("Content-Length must be a number.") from exc
        if length <= 0:
            raise ValueError("A JSON request body is required.")
        if length > MAX_REQUEST_SIZE:
            raise ValueError("Request body is too large.")
        try:
            data = json.loads(self.rfile.read(length))
        except (UnicodeDecodeError, json.JSONDecodeError) as exc:
            raise ValueError(f"Invalid JSON request: {exc}") from exc
        if not isinstance(data, dict):
            raise ValueError("Request body must be a JSON object.")
        return data

    def _send_json(self, status, value):
        self._send_bytes(status, json.dumps(value).encode("utf-8"), "application/json; charset=utf-8")

    def _send_bytes(self, status, content, content_type):
        self.send_response(status)
        self.send_header("Content-Type", content_type)
        self.send_header("Content-Length", str(len(content)))
        self.send_header("X-Content-Type-Options", "nosniff")
        self.send_header("X-Frame-Options", "DENY")
        self.send_header("Cache-Control", "no-store")
        self.end_headers()
        self.wfile.write(content)


def main():
    parser = argparse.ArgumentParser(description="Configure the Raspberry Pi DMX bridge from a web page.")
    parser.add_argument("--host", default="0.0.0.0", help="Web interface bind address (default: all interfaces)")
    parser.add_argument("--port", type=int, default=8080, help="Web interface port (default: 8080)")
    args = parser.parse_args()
    if not 1 <= args.port <= 65535:
        parser.error("--port must be between 1 and 65535")

    manager = BridgeManager()
    server = SetupServer((args.host, args.port), manager)
    logging.info("DMX setup page listening at http://%s:%d", args.host, args.port)
    try:
        server.serve_forever()
    except KeyboardInterrupt:
        logging.info("Stopping web setup server")
    finally:
        manager.stop()
        server.server_close()


if __name__ == "__main__":
    logging.basicConfig(level=logging.INFO, format="%(asctime)s %(levelname)s %(message)s")
    main()
