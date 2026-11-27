#!/usr/bin/env python3
import argparse
import logging
import socket
import struct
import threading
import time


ARTNET_PORT = 6454
SACN_PORT = 5568
DMX_SLOTS = 512
SACN_IDENTIFIER = b"ASC-E1.17\x00\x00\x00"


def parse_artnet(packet, universe):
    if len(packet) < 18 or packet[:8] != b"Art-Net\x00":
        return None
    if struct.unpack_from("<H", packet, 8)[0] != 0x5000:
        return None
    if struct.unpack_from(">H", packet, 10)[0] < 14:
        return None
    if struct.unpack_from("<H", packet, 14)[0] != universe:
        return None

    data_length = struct.unpack_from(">H", packet, 16)[0]
    if data_length < 2 or data_length > DMX_SLOTS or len(packet) < 18 + data_length:
        return None
    return packet[18:18 + data_length]


def parse_sacn(packet, universe):
    if len(packet) < 126 or packet[:4] != b"\x00\x10\x00\x00":
        return None
    if packet[4:16] != SACN_IDENTIFIER:
        return None
    if struct.unpack_from(">I", packet, 18)[0] != 0x00000004:
        return None
    if struct.unpack_from(">I", packet, 40)[0] != 0x00000002:
        return None
    if packet[117] != 0x02 or packet[118] != 0xA1:
        return None
    if struct.unpack_from(">H", packet, 113)[0] != universe:
        return None
    property_count = struct.unpack_from(">H", packet, 123)[0]
    if property_count < 1 or property_count > DMX_SLOTS + 1:
        return None
    if len(packet) < 125 + property_count or packet[125] != 0:
        return None
    return packet[126:125 + property_count]


class FrameState:
    def __init__(self):
        self._lock = threading.Lock()
        self._slots = bytes(DMX_SLOTS)

    def update(self, slots):
        frame = bytes(slots[:DMX_SLOTS]).ljust(DMX_SLOTS, b"\x00")
        with self._lock:
            self._slots = frame

    def snapshot(self):
        with self._lock:
            return self._slots


def listen_artnet(state, universe):
    sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    sock.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
    sock.bind(("", ARTNET_PORT))
    logging.info("Listening for Art-Net on UDP %d, universe %d", ARTNET_PORT, universe)
    while True:
        packet, _ = sock.recvfrom(2048)
        slots = parse_artnet(packet, universe)
        if slots is not None:
            state.update(slots)


def listen_sacn(state, universe):
    group = "239.255.%d.%d" % (universe >> 8, universe & 0xFF)
    sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM, socket.IPPROTO_UDP)
    sock.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
    sock.bind(("", SACN_PORT))
    membership = socket.inet_aton(group) + socket.inet_aton("0.0.0.0")
    sock.setsockopt(socket.IPPROTO_IP, socket.IP_ADD_MEMBERSHIP, membership)
    logging.info("Listening for sACN on UDP %d, universe %d (%s)", SACN_PORT, universe, group)
    while True:
        packet, _ = sock.recvfrom(1500)
        slots = parse_sacn(packet, universe)
        if slots is not None:
            state.update(slots)


def output_dmx(state, port, fps):
    try:
        import serial
    except ImportError as exc:
        raise RuntimeError("pyserial is required; install it with: pip install -r requirements.txt") from exc

    with serial.Serial(
        port=port,
        baudrate=250000,
        bytesize=serial.EIGHTBITS,
        parity=serial.PARITY_NONE,
        stopbits=serial.STOPBITS_TWO,
        timeout=1,
        write_timeout=1,
    ) as dmx_port:
        logging.info("Sending DMX through %s at 250000 baud, 8N2", port)
        frame_interval = 1.0 / fps
        while True:
            frame_start = time.monotonic()
            dmx_port.break_condition = True
            time.sleep(0.0001)
            dmx_port.break_condition = False
            time.sleep(0.000012)
            dmx_port.write(b"\x00" + state.snapshot())
            remaining = frame_interval - (time.monotonic() - frame_start)
            if remaining > 0:
                time.sleep(remaining)


def main():
    parser = argparse.ArgumentParser(description="Receive Art-Net/sACN and output DMX over USB serial.")
    parser.add_argument("--port", required=True, help="USB serial device, e.g. /dev/ttyUSB0")
    parser.add_argument("--artnet-universe", type=int, default=0, help="Art-Net Port-Address (0-32767)")
    parser.add_argument("--sacn-universe", type=int, default=1, help="sACN universe (1-63999)")
    parser.add_argument("--fps", type=float, default=30, help="DMX refresh rate (1-44, default: 30)")
    parser.add_argument("--protocol", choices=("artnet", "sacn", "both"), default="both")
    args = parser.parse_args()

    if not 0 <= args.artnet_universe <= 32767:
        parser.error("--artnet-universe must be between 0 and 32767")
    if not 1 <= args.sacn_universe <= 63999:
        parser.error("--sacn-universe must be between 1 and 63999")
    if not 1 <= args.fps <= 44:
        parser.error("--fps must be between 1 and 44")

    state = FrameState()
    if args.protocol in ("artnet", "both"):
        threading.Thread(
            target=listen_artnet,
            args=(state, args.artnet_universe),
            name="artnet-listener",
            daemon=True,
        ).start()
    if args.protocol in ("sacn", "both"):
        threading.Thread(
            target=listen_sacn,
            args=(state, args.sacn_universe),
            name="sacn-listener",
            daemon=True,
        ).start()

    output_dmx(state, args.port, args.fps)


if __name__ == "__main__":
    logging.basicConfig(level=logging.INFO, format="%(asctime)s %(levelname)s %(message)s")
    try:
        main()
    except KeyboardInterrupt:
        logging.info("Stopping DMX output")
    except Exception:
        logging.exception("DMX bridge stopped")
        raise
