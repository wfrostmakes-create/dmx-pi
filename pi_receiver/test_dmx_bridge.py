import struct
import unittest

from dmx_bridge import DMX_SLOTS, FrameState, parse_artnet, parse_sacn


def artnet_packet(universe=0, slots=b"\x10\x20"):
    return (
        b"Art-Net\x00"
        + struct.pack("<H", 0x5000)
        + struct.pack(">H", 14)
        + b"\x00\x00"
        + struct.pack("<H", universe)
        + struct.pack(">H", len(slots))
        + slots
    )


def sacn_packet(universe=1, slots=b"\x10\x20"):
    property_values = b"\x00" + slots
    packet = bytearray(126 + len(slots))
    packet[0:4] = b"\x00\x10\x00\x00"
    packet[4:16] = b"ASC-E1.17\x00\x00\x00"
    struct.pack_into(">H", packet, 16, 0x7000 | (len(packet) - 16))
    struct.pack_into(">I", packet, 18, 0x00000004)
    struct.pack_into(">H", packet, 38, 0x7000 | (len(packet) - 38))
    struct.pack_into(">I", packet, 40, 0x00000002)
    packet[44:108] = b"Test sender".ljust(64, b"\x00")
    packet[108] = 100
    struct.pack_into(">H", packet, 113, universe)
    struct.pack_into(">H", packet, 115, 0x7000 | (len(packet) - 115))
    packet[117:123] = b"\x02\xA1\x00\x00\x00\x01"
    struct.pack_into(">H", packet, 123, len(property_values))
    packet[125:] = property_values
    return bytes(packet)


class DmxBridgeTests(unittest.TestCase):
    def test_artnet_reads_matching_universe_and_slots(self):
        packet = artnet_packet()
        self.assertEqual(parse_artnet(packet, 0), b"\x10\x20")
        self.assertIsNone(parse_artnet(packet, 1))
        self.assertIsNone(parse_artnet(packet[:-1], 0))

    def test_sacn_reads_matching_universe_and_slots(self):
        packet = sacn_packet()
        self.assertEqual(parse_sacn(packet, 1), b"\x10\x20")
        self.assertIsNone(parse_sacn(packet, 2))
        self.assertIsNone(parse_sacn(packet[:-1], 1))

    def test_frame_state_pads_and_truncates_to_dmx_universe(self):
        state = FrameState()
        state.update(b"\x7f")
        self.assertEqual(state.snapshot(), b"\x7f" + bytes(DMX_SLOTS - 1))
        state.update(bytes([1]) * (DMX_SLOTS + 1))
        self.assertEqual(len(state.snapshot()), DMX_SLOTS)
