# simple pc start
start recever
start the senser
"C:\dmx-pi\build\gui-fade\DmxSender.Gui.exe"
# Raspberry Pi DMX bridge

This project contains a Raspberry Pi receiver, a Windows console sender, a Windows graphical sender, and a Python client for changing channels in a running Windows sender. Both desktop apps can output Art-Net or sACN (E1.31); the receiver continuously sends the latest 512-channel frame to a USB serial adapter.

## Important adapter limitation

USB-A only describes the plug, not the adapter's DMX electronics. This receiver uses a serial DMX output mode at 250000 baud, 8 data bits, no parity, and 2 stop bits, and asserts a USB serial BREAK for each frame. The adapter must expose a Linux serial port and support those settings and BREAK timing. Some USB-to-RS485 adapters cannot do this reliably and are not DMX interfaces. Since the model is unknown, compatibility cannot be guaranteed; test the adapter before connecting valuable equipment. An ENTTEC DMX USB Pro-compatible interface is a more predictable option, but requires a dedicated adapter driver rather than this generic serial mode.

## Raspberry Pi receiver

Install Python 3 and the project dependency on the Pi:

```text
cd pi_receiver
python3 -m pip install -r requirements.txt
```

### Configure the receiver from a web page

Start the setup page on the Pi:

```text
cd pi_receiver
python3 web_setup.py
```

Find the Pi's address with `hostname -I`, then open `http://<Pi-IP>:8080` from a browser on the same trusted network. The page lets you select a USB serial device, choose Art-Net, sACN, or both, set universes and frame rate, and start or stop the receiver. Settings are saved under `~/.config/dmx-pi/web-config.json`.

The setup page has no password and can control the DMX output. Use it only on a trusted private network; do not forward port 8080 from your router or expose it to the internet. It binds to all network interfaces by default.

The Linux user running the receiver needs permission to access the serial adapter. On Raspberry Pi OS, add that user to the `dialout` group if needed, then log out and back in:

```text
sudo usermod -aG dialout $USER
```

### Run the receiver on a Windows PC

A Windows-specific launcher is in `windows_receiver`. Run these commands in Command Prompt (not at Python's `>>>` prompt):

```text
cd /d C:\dmx-pi
py -3 -m pip install -r windows_receiver\requirements.txt
windows_receiver\run_web_setup.bat
```

If the repository is in a different location, change `C:\dmx-pi` to that folder. Open `http://127.0.0.1:8080` on the PC, or use its IPv4 address from another device on the trusted LAN. The page lists detected COM ports. See [windows_receiver/README.md](./windows_receiver/README.md) for details.

In PowerShell, use `Set-Location C:\dmx-pi` instead of the `cd /d` line.

To build a single self-contained receiver executable that opens the setup page in your browser, install the .NET 8 SDK and run `dotnet publish windows_receiver_exe\DmxPiReceiver.csproj -c Release -o build\windows-receiver-exe` from the repository root. Start `build\windows-receiver-exe\DmxPiReceiver.exe`; this version does not require Python or pip. See [windows_receiver/README.md](./windows_receiver/README.md).

### Start the receiver from the command line

Find the adapter's serial device (often `/dev/ttyUSB0` or `/dev/ttyACM0`) and start the bridge:

```text
python3 dmx_bridge.py --port /dev/ttyUSB0 --protocol both
```

The defaults are Art-Net universe 0 and sACN universe 1. To receive one protocol only or change universes:

```text
python3 dmx_bridge.py --port /dev/ttyUSB0 --protocol artnet --artnet-universe 0
python3 dmx_bridge.py --port /dev/ttyUSB0 --protocol sacn --sacn-universe 1
```

Allow inbound UDP 6454 for Art-Net or UDP 5568 for sACN on the Pi's network. sACN uses universe multicast; the sender and Pi should be on a network that permits multicast.

## Windows console sender

The console sender is in the `sender` folder. Install the .NET 8 SDK on Windows and run:

```text
dotnet run --project sender\DmxSender.csproj -- --protocol artnet --target 192.168.1.50 --universe 0
```

For sACN multicast universe 1:

```text
dotnet run --project sender\DmxSender.csproj -- --protocol sacn --universe 1
```

The prompt accepts `set <channel 1-512> <value 0-255>`, `fill <value>`, `clear`, `show`, and `quit`. It sends frames at 30 frames per second. Build a self-contained executable with:

```text
dotnet publish sender\DmxSender.csproj -c Release -r win-x64 --self-contained true -o build\console
```

The executable will be `build\console\DmxSender.exe`.

## Windows graphical sender

The GUI is in the separate `sender_gui` folder. It provides protocol, target IP, universe, start/stop controls, and a scrollable control for all 512 channels.

```text
dotnet run --project sender_gui\DmxSender.Gui.csproj
dotnet publish sender_gui\DmxSender.Gui.csproj -c Release -r win-x64 --self-contained true -o build\gui
```

The graphical executable will be `build\gui\DmxSender.Gui.exe`. For Art-Net, enter the Pi's IPv4 address. For sACN multicast, leave the target address blank and select the intended universe.

## Change channels from Python

Either Windows sender app exposes a localhost-only control socket on port 47652 while it is running. The Python client is in `python_client\dmx_control.py` and uses only the Python standard library:

```python
from dmx_control import fade_channel, fade_channels, set_channel, set_channels

set_channel(1, 255)             # channel 1 to full
set_channels({2: 128, 3: 64})  # update several channels
fade_channel(1, 0, duration=2)  # fade channel 1 to off over 2 seconds
fade_channels({2: 255, 3: 0}, duration=3)
```

Add `python_client` to your Python import path or run your script from that folder. The chosen sender app must be running; its own protocol/network settings determine where the updated DMX data is sent. The console and GUI apps use the same local port, so run one sender app at a time.

For readback, fade options, and more examples, see [python_client/README.md](./python_client/README.md).

## Tests

Run the receiver's parser and frame tests with:

```text
cd pi_receiver
python3 -m unittest
```

Run the Python sender-client tests on Windows with:

```text
cd python_client
py -3 -m unittest -v
```
