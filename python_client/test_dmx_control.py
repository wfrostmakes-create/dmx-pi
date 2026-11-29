import unittest
from unittest.mock import patch

import dmx_control


class FakeClock:
    def __init__(self):
        self.now = 0.0

    def monotonic(self):
        return self.now

    def sleep(self, duration):
        self.now += duration


class DmxControlTests(unittest.TestCase):
    def test_single_channel_fade_starts_from_current_value(self):
        clock = FakeClock()
        frames = []
        with (
            patch("dmx_control.get_channels", return_value={1: 20}),
            patch("dmx_control.set_channels", side_effect=lambda values, **kwargs: frames.append(values)),
            patch("dmx_control.time.monotonic", side_effect=clock.monotonic),
            patch("dmx_control.time.sleep", side_effect=clock.sleep),
        ):
            result = dmx_control.fade_channel(1, 80, 1, fps=2)

        self.assertTrue(result)
        self.assertEqual(frames, [{1: 50}, {1: 80}])
        self.assertAlmostEqual(clock.now, 1.0)

    def test_multiple_channels_fade_together_and_zero_duration_is_immediate(self):
        frames = []
        with (
            patch("dmx_control.get_channels", return_value={1: 0, 2: 100}),
            patch("dmx_control.set_channels", side_effect=lambda values, **kwargs: frames.append(values)),
            patch("dmx_control.time.monotonic", return_value=0),
        ):
            dmx_control.fade_channels({1: 200, 2: 0}, 0, fps=30)

        self.assertEqual(frames, [{1: 200, 2: 0}])

    def test_fade_rejects_invalid_duration_fps_and_targets(self):
        for duration in (-1, float("nan"), float("inf"), True):
            with self.subTest(duration=duration), self.assertRaises(ValueError):
                dmx_control.fade_channels({1: 255}, duration)

        with self.assertRaises(ValueError):
            dmx_control.fade_channels({513: 255}, 1)
        with self.assertRaises(ValueError):
            dmx_control.fade_channels({1: 255}, 1, fps=31)

    def test_channel_readback_explains_when_sender_is_out_of_date(self):
        with patch(
            "dmx_control._request",
            side_effect=ValueError("Expected channel and value, or a channels object."),
        ):
            with self.assertRaisesRegex(RuntimeError, "running sender is out of date"):
                dmx_control.get_channels()


if __name__ == "__main__":
    unittest.main()
