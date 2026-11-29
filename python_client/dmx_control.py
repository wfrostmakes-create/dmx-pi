import json
import math
import socket
import time


DEFAULT_HOST = "127.0.0.1"
DEFAULT_PORT = 47652


def set_channel(channel, value, host=DEFAULT_HOST, port=DEFAULT_PORT, timeout=2.0):
    """Set one 1-based DMX channel in a running Windows sender app."""
    return set_channels({channel: value}, host=host, port=port, timeout=timeout)


def set_channels(channels, host=DEFAULT_HOST, port=DEFAULT_PORT, timeout=2.0):
    """Set multiple 1-based DMX channels in a running Windows sender app."""
    _validate_channels(channels)
    _request({"channels": channels}, host, port, timeout)
    return True


def get_channels(host=DEFAULT_HOST, port=DEFAULT_PORT, timeout=2.0):
    """Return the current values for channels 1 through 512 as a channel-to-value dict."""
    try:
        result = _request({"action": "get"}, host, port, timeout)
    except ValueError as exception:
        if exception.args and exception.args[0] == "Expected channel and value, or a channels object.":
            raise RuntimeError(
                "The running sender is out of date and cannot read channel levels. "
                "Close it, publish the latest sender, and start the new EXE."
            ) from exception
        raise

    values = result.get("channels")
    if not isinstance(values, list) or len(values) != 512:
        raise RuntimeError("The DMX sender returned an invalid channel snapshot.")
    if any(type(value) is not int or not 0 <= value <= 255 for value in values):
        raise RuntimeError("The DMX sender returned invalid channel values.")
    return {channel: values[channel - 1] for channel in range(1, 513)}


def fade_channel(
    channel,
    target_value,
    duration,
    fps=30,
    host=DEFAULT_HOST,
    port=DEFAULT_PORT,
    timeout=2.0,
):
    """Linearly fade one channel from its current value to target_value over duration seconds."""
    return fade_channels(
        {channel: target_value},
        duration,
        fps=fps,
        host=host,
        port=port,
        timeout=timeout,
    )


def fade_channels(
    targets,
    duration,
    fps=30,
    host=DEFAULT_HOST,
    port=DEFAULT_PORT,
    timeout=2.0,
):
    """Linearly fade multiple channels from their current values to targets."""
    _validate_channels(targets)
    duration = _validate_duration(duration)
    if type(fps) is not int or not 1 <= fps <= 30:
        raise ValueError("fps must be an integer from 1 through 30.")

    start_values = get_channels(host=host, port=port, timeout=timeout)
    starts = {channel: start_values[channel] for channel in targets}
    steps = max(1, math.ceil(duration * fps))
    start_time = time.monotonic()

    for step in range(1, steps + 1):
        if duration > 0:
            deadline = start_time + duration * step / steps
            remaining = deadline - time.monotonic()
            if remaining > 0:
                time.sleep(remaining)

        fraction = step / steps
        values = {
            channel: round(starts[channel] + (target - starts[channel]) * fraction)
            for channel, target in targets.items()
        }
        set_channels(values, host=host, port=port, timeout=timeout)

    return True


def _validate_channels(channels):
    if not isinstance(channels, dict) or not channels:
        raise ValueError("Provide at least one channel update.")
    for channel, value in channels.items():
        if type(channel) is not int or not 1 <= channel <= 512:
            raise ValueError("Channel numbers must be integers from 1 through 512.")
        if type(value) is not int or not 0 <= value <= 255:
            raise ValueError("Channel values must be integers from 0 through 255.")


def _validate_duration(duration):
    if isinstance(duration, bool) or not isinstance(duration, (int, float)):
        raise ValueError("duration must be a finite number of seconds greater than or equal to 0.")
    duration = float(duration)
    if not math.isfinite(duration) or duration < 0:
        raise ValueError("duration must be a finite number of seconds greater than or equal to 0.")
    return duration


def _request(data, host, port, timeout):
    payload = json.dumps(data, separators=(",", ":")).encode("utf-8") + b"\n"
    with socket.create_connection((host, port), timeout=timeout) as connection:
        connection.settimeout(timeout)
        connection.sendall(payload)
        response = bytearray()
        while not response.endswith(b"\n"):
            chunk = connection.recv(4096)
            if not chunk:
                raise ConnectionError("The DMX sender closed the control connection without a response.")
            response.extend(chunk)
            if len(response) > 4096:
                raise RuntimeError("The DMX sender returned an oversized control response.")

    result = json.loads(response)
    if not result.get("ok"):
        raise ValueError(result.get("error", "The DMX sender rejected the channel update."))
    return result
