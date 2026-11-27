# Raspberry Pi DMX bridge

This project contains a Raspberry Pi receiver and a Windows console sender. The sender provides a small live channel control prompt; the receiver accepts Art-Net or sACN (E1.31) and continuously sends the latest 512-channel frame to a USB serial adapter.

## Important adapter limitation

USB-A only describes the plug, not the adapter's DMX electronics. This receiver uses a serial DMX output mode at 250000 baud, 8 data bits, no parity, and 2 stop bits, and asserts a USB serial BREAK for each frame. The adapter must expose a Linux serial port and support those settings and BREAK timing. Some USB-to-RS485 adapters cannot do this reliably and are not DMX interfaces. Since the model is unknown, compatibility cannot be guaranteed; test the adapter before connecting valuable equipment. An ENTTEC DMX USB Pro-compatible interface is a more predictable option, but requires a dedicated adapter driver rather than this generic serial mode.

## Raspberry Pi receiver

Install Python 3 and the project dependency on the Pi:

```text
cd pi_receiver
python3 -m pip install -r requirements.txt
```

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

## Windows sender

Install the .NET 8 SDK on Windows. From the repository directory, run:

```text
dotnet run --project sender\DmxSender.csproj -- --protocol artnet --target 192.168.1.50 --universe 0
```

For sACN multicast universe 1:

```text
dotnet run --project sender\DmxSender.csproj -- --protocol sacn --universe 1
```

The prompt accepts `set <channel 1-512> <value 0-255>`, `fill <value>`, `clear`, `show`, and `quit`. It sends frames at 30 frames per second. Publish a Windows executable with:

```text
dotnet publish sender\DmxSender.csproj -c Release -r win-x64 --self-contained true
```

The published executable is under `sender\bin\Release\net8.0\win-x64\publish\DmxSender.exe`.

## Tests

Run the receiver's parser and frame tests with:

```text
cd pi_receiver
python3 -m unittest
```
