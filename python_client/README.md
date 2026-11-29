# Python DMX sender control

This client controls channel levels in a running Windows console or graphical sender. Start one sender app first; it must be sending Art-Net or sACN to the receiver. The Python client updates the sender's live DMX frame through its localhost control socket on port 47652.

The client uses only Python's standard library. Run your script from this folder, or add `python_client` to `sys.path`:

```python
from dmx_control import fade_channel, fade_channels, get_channels, set_channel, set_channels
```

Fades and `get_channels()` require sender executables built from the current source, which supports channel readback. If you have an older EXE open, close it and rebuild/publish the console or GUI sender using the commands in the repository's main README.

## Set channel values

Channel numbers start at 1 and go through 512. Values range from 0 (off) to 255 (full):

```python
set_channel(1, 255)
set_channels({2: 128, 3: 64})
```

## Read the current frame

`get_channels()` returns a dictionary of all 512 current channel values:

```python
levels = get_channels()
print(levels[1])  # current value of channel 1
```

## Fade one channel

`fade_channel(channel, target_value, duration)` linearly fades from the channel's current value to the target over the requested number of seconds:

```python
fade_channel(1, 255, duration=3)  # fade channel 1 to full over 3 seconds
fade_channel(1, 0, duration=1.5, fps=20)
```

## Fade several channels together

`fade_channels({channel: target_value, ...}, duration)` reads their current values once, then updates them together throughout the fade:

```python
fade_channels({1: 255, 2: 128, 3: 0}, duration=4)
```

The default update rate is 30 steps per second, matching the sender's DMX output rate. Set `fps` between 1 and 30 to reduce the update rate. A duration of `0` applies the target values immediately.

Both fade functions block until the fade finishes. If another script or a person changes a fading channel at the same time, the fade will continue to write its interpolated values. They return `True` on success and raise a socket error if no sender is running or a `ValueError` if an input is invalid. The sender app must remain open while the script runs.

## Run the client tests

From Command Prompt or PowerShell:

```text
cd C:\dmx-pi\python_client
py -3 -m unittest -v
```
