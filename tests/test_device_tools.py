"""O(1) regressions for device commands. Native audio setters and hardware are never called."""
import unittest
from threading import Event
from unittest.mock import patch

from backend import device_tools as devices


class DeviceToolTests(unittest.TestCase):
    """Check model input boundaries and exact property selection with simulated endpoints."""

    def test_invalid_volume(self) -> None:
        """Do not coerce signed amounts, booleans or numeric text into device writes."""
        with patch.object(devices, "_volume") as access:
            for value in (-1, 101, 1.5, "75", True, False, None):
                with self.assertRaises(ValueError):
                    devices.perform("set_volume", {"percent": value}, Event())
            access.assert_not_called()

    def test_malformed_tools(self) -> None:
        """Prevent model strings from reaching inventory commands and reject ambiguous mute."""
        for name, arguments in (("list_devices", {"kind": "audio; whoami"}),
                                ("set_mute", {"state": "toggle"}),
                                ("set_volume", {"percent": 10, "state": "unmute"}),
                                ("unknown", {})):
            with self.assertRaises(ValueError):
                devices.perform(name, arguments, Event())

    def test_read_only(self) -> None:
        """Empty arguments must produce no mutating native call."""
        with patch.object(devices, "_read_volume", return_value=(19, False)), \
             patch.object(devices, "_invoke") as invoke:
            reply = devices._apply_volume(None, "测试", {}, Event())
            invoke.assert_not_called()
            self.assertIn("19%", reply)
            self.assertIn("未静音", reply)

    def test_volume_only(self) -> None:
        """A volume write must never unmute."""
        with patch.object(devices, "_read_volume", return_value=(37, True)), \
             patch.object(devices, "_invoke") as invoke:
            reply = devices._apply_volume(None, "测试", {"percent": 37}, Event())
            invoke.assert_called_once()
            self.assertEqual(invoke.call_args.args[1], devices.WRITE_LEVEL)
            self.assertAlmostEqual(invoke.call_args.args[2].value, .37)
            self.assertIn("已静音", reply)

    def test_mute_only(self) -> None:
        """Setting mute and clearing mute must not alter the volume level."""
        for state, muted in (("mute", True), ("unmute", False)):
            with patch.object(devices, "_read_volume", return_value=(67, muted)), \
                 patch.object(devices, "_invoke") as invoke:
                devices._apply_volume(None, "测试", {"state": state}, Event())
                invoke.assert_called_once()
                self.assertEqual(invoke.call_args.args[1], devices.WRITE_MUTE)
                self.assertEqual(invoke.call_args.args[2].value, int(muted))

    def test_failed_readback(self) -> None:
        """Report an unverified change rather than guessing success or repeating it."""
        with patch.object(devices, "_read_volume", return_value=(12, True)), \
             patch.object(devices, "_invoke") as invoke, self.assertRaises(RuntimeError):
            devices._apply_volume(None, "测试", {"percent": 22}, Event())
        invoke.assert_called_once()

    def test_cancel_before_write(self) -> None:
        """A cancellation at dispatch or immediately before COM delivery blocks the write."""
        signal = Event()
        signal.set()
        with patch.object(devices, "_invoke") as invoke:
            with self.assertRaises(InterruptedError):
                devices.perform("set_mute", {"state": "unmute"}, signal)
            with self.assertRaises(InterruptedError):
                devices._apply_volume(None, "测试", {"percent": 26}, signal)
            invoke.assert_not_called()


if __name__ == "__main__":
    unittest.main()
