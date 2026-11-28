import json
import tempfile
import threading
import os
import unittest
from pathlib import Path
from unittest.mock import patch, Mock
from urllib.error import HTTPError
from urllib.request import Request, urlopen

from web_setup import BridgeManager, DEFAULT_CONFIG, SetupServer, normalize_config


VALID_PORT = "COM8" if os.name == "nt" else "/dev/serial/by-id/usb-DMX"


class WebSetupTests(unittest.TestCase):
    def test_config_validation_and_defaults(self):
        self.assertEqual(normalize_config({}), DEFAULT_CONFIG)
        config = normalize_config({
            "port": VALID_PORT,
            "protocol": "sacn",
            "sacn_universe": 42,
            "fps": 25,
        })
        self.assertEqual(config["port"], VALID_PORT)
        self.assertEqual(config["protocol"], "sacn")
        self.assertEqual(config["sacn_universe"], 42)
        self.assertEqual(config["fps"], 25)

    def test_config_validation_rejects_bad_device_and_ranges(self):
        for config in (
            {"port": "not-a-device" if os.name == "nt" else "/etc/passwd"},
            {"port": "not-a-device" if os.name == "nt" else "/dev/../etc/passwd"},
            {"protocol": "custom"},
            {"artnet_universe": 32768},
            {"sacn_universe": 0},
            {"fps": 45},
        ):
            with self.subTest(config=config):
                with self.assertRaises(ValueError):
                    normalize_config(config)

    def test_web_config_persists_and_receiver_start_stop_is_managed(self):
        with tempfile.TemporaryDirectory() as directory:
            config_path = Path(directory) / "web-config.json"
            manager = BridgeManager(config_path=config_path)
            port = "COM7" if os.name == "nt" else "/dev/ttyUSB1"
            config = {**DEFAULT_CONFIG, "port": port, "protocol": "artnet"}
            process = Mock()
            process.poll.return_value = None
            process.wait.side_effect = lambda timeout=None: setattr(process, "returncode", -15)
            process.returncode = None
            with patch("web_setup.subprocess.Popen", return_value=process) as popen:
                started = manager.start(config)
                self.assertTrue(started["running"])
                self.assertTrue(config_path.exists())
                command = popen.call_args.args[0]
                self.assertIn("--protocol", command)
                self.assertIn("artnet", command)
                with self.assertRaises(RuntimeError):
                    manager.save_config(config)
                stopped = manager.stop()

            self.assertFalse(stopped["running"])
            self.assertEqual(stopped["error"], "")
            process.terminate.assert_called_once()
            saved = json.loads(config_path.read_text(encoding="utf-8"))
            self.assertEqual(saved["port"], port)

    def test_page_and_status_endpoint(self):
        with tempfile.TemporaryDirectory() as directory:
            manager = BridgeManager(config_path=Path(directory) / "web-config.json")
            server = SetupServer(("127.0.0.1", 0), manager)
            thread = threading.Thread(target=server.serve_forever, daemon=True)
            thread.start()
            base_url = f"http://127.0.0.1:{server.server_port}"
            try:
                with urlopen(base_url + "/", timeout=2) as response:
                    page = response.read().decode("utf-8")
                    self.assertIn("Pi DMX Bridge", page)
                    self.assertIn("Trusted network only", page)
                with urlopen(base_url + "/api/status", timeout=2) as response:
                    status = json.loads(response.read())
                    self.assertFalse(status["running"])
                    self.assertEqual(status["config"], DEFAULT_CONFIG)
                request = Request(
                    base_url + "/api/config",
                    data=b'{"port":"/etc/passwd"}',
                    headers={"Content-Type": "application/json"},
                    method="POST",
                )
                with self.assertRaises(HTTPError) as error:
                    urlopen(request, timeout=2)
                self.assertEqual(error.exception.code, 400)
            finally:
                server.shutdown()
                server.server_close()
                thread.join(timeout=2)


if __name__ == "__main__":
    unittest.main()
