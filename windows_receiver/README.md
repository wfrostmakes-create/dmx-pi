# Windows DMX receiver setup

This folder starts the Python DMX receiver and its browser-based setup page on Windows. The receiver logic is shared with `pi_receiver`; the web page detects Windows COM ports.

## Standalone receiver EXE

The .NET version is in the separate `windows_receiver_exe` folder. It includes the browser setup page and DMX receiver in one self-contained Windows executable; it does not require Python or pip. From the repository root, build it with the .NET 8 SDK:

```text
dotnet publish windows_receiver_exe\DmxPiReceiver.csproj -c Release -o build\windows-receiver-exe
```

Double-click `build\windows-receiver-exe\DmxPiReceiver.exe`. It opens the setup page in your browser at `http://127.0.0.1:8080`. Keep the small receiver window open while using DMX.

## Install and run

Run these commands in **Command Prompt**, not at Python's `>>>` prompt. For this checkout, open Command Prompt and change to the repository folder first:

```text
cd /d C:\dmx-pi
py -3 -m pip install -r windows_receiver\requirements.txt
```

If the repository is in a different folder, replace `C:\dmx-pi` with its location. After the install finishes, start the setup page:

```text
windows_receiver\run_web_setup.bat
```

In PowerShell, use `Set-Location C:\dmx-pi` instead of the `cd /d` line.

You can also run the setup page directly:

```text
py -3 windows_receiver\web_setup.py
```

On the Windows PC, open `http://127.0.0.1:8080`. To use the page from another device on the same trusted network, find the PC's IPv4 address with `ipconfig` and open `http://<PC-IP>:8080`. Allow Python through Windows Firewall on private networks if prompted.

Select the adapter's COM port, choose Art-Net, sACN, or both, and set the universes and frame rate. Settings are saved in the current Windows user's `.config\dmx-pi` folder.

## Security and adapter notes

The page has no password and binds to all network interfaces. Use it only on a trusted private network; do not expose port 8080 to the internet or forward it from your router.

The USB-DMX adapter must support 250000 baud, 8N2, and USB-controlled BREAK. PySerial can open Windows COM ports, but adapter and Windows driver timing vary. A generic USB-to-RS485 adapter may not be capable of transmitting DMX correctly. Test with your exact adapter and lights.
