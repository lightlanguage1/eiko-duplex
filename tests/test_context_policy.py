"""Offline context regressions. O(test input length), no model or desktop access."""
import unittest
from unittest.mock import patch

from backend.context_policy import SessionReuse, fc_window
from backend.omni_client import _build_session


class ContextPolicyTests(unittest.TestCase):
    def test_window(self) -> None:
        """Only FC sessions should use unit-based eviction."""
        with patch("backend.context_policy.engine_capacity", return_value=262144):
            settings = _build_session(True, [{"name":"observe"}], "")["payload"]["config"]
        self.assertEqual(settings["sliding_window_mode"], "kv_surgery")
        self.assertEqual(settings["context_max_units"], 1024)
        self.assertEqual(fc_window(16384)["context_max_units"], 64)
        self.assertNotIn("config", _build_session(True, None, "")["payload"])

    def test_frames(self) -> None:
        """Different sources, operations and periodic refresh must reach the model."""
        cache = SessionReuse()
        with patch("backend.context_policy.time.monotonic", side_effect=[0,1,2,3,4,16,17]):
            self.assertEqual(cache.frame("a","live"), "a")
            self.assertFalse(cache.frame("a","live"))
            self.assertEqual(cache.frame("a","desktop"), "a")
            self.assertEqual(cache.frame("b","desktop"), "b")
            self.assertEqual(cache.frame("b","desktop",True), "b")
            self.assertEqual(cache.frame("b","desktop"), "b")
            cache.reset()
            self.assertEqual(cache.frame("b","desktop"), "b")
            self.assertEqual(cache.frames_saved, 1)

    def test_replies(self) -> None:
        """Unseen suffixes, different arguments and failures invalidate reuse."""
        cache = SessionReuse()
        packet = dict(tool="observe",status="done",observation="说明"*120)
        with patch("backend.context_policy.time.monotonic", side_effect=[0,1,2,3,12]):
            full = cache.receipt(packet, {}, "a")
            self.assertLess(len(cache.receipt(packet, {}, "a")), len(full))
            self.assertEqual(cache.receipt(packet, {}, "b"), full)
            self.assertEqual(cache.receipt(packet, {"page":2}, "b"), full)
            self.assertEqual(cache.receipt(packet, {"page":2}, "b"), full)
        for changes in [dict(status="failed"), dict(tool="open_app")]:
            for i in range(2):
                self.assertIn(packet["observation"], cache.receipt(packet | changes, {}))
        self.assertEqual(cache.receipts_saved, 1)
