import json
import socket


DEFAULT_HOST = "127.0.0.1"
DEFAULT_PORT = 47652


def set_channel(channel, value, host=DEFAULT_HOST, port=DEFAULT_PORT, timeout=2.0):
    """Set one 1-based DMX channel in a running Windows sender app."""
    return set_channels({channel: value}, host=host, port=port, timeout=timeout)


def set_channels(channels, host=DEFAULT_HOST, port=DEFAULT_PORT, timeout=2.0):
    """Set multiple 1-based DMX channels in a running Windows sender app."""
    if not channels:
        raise ValueError("Provide at least one channel update.")

    for channel, value in channels.items():
        if not isinstance(channel, int) or not 1 <= channel <= 512:
            raise ValueError("Channel numbers must be integers from 1 through 512.")
        if not isinstance(value, int) or not 0 <= value <= 255:
            raise ValueError("Channel values must be integers from 0 through 255.")

    payload = json.dumps({"channels": channels}, separators=(",", ":")).encode("utf-8") + b"\n"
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
    return True
