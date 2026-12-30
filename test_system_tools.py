"""Clock, routing and cancellation checks. O(tool count), no live UI input."""
import asyncio
import json
import threading
from datetime import datetime
from unittest import TestCase, IsolatedAsyncioTestCase, main
from unittest.mock import AsyncMock, Mock, patch

import actions
import system_tools
from omni_client import _build_session
from tools_omni import PROMPT, TOOLS


class SystemToolsTests(TestCase):
    """Validate clock rollover, schema consistency and readback."""

    def test_midnight(self) -> None:
        """Date and weekday roll over even if a session stays open."""
        before = datetime.fromisoformat("2026-12-30T23:59:59+08:00")
        after = datetime.fromisoformat("2026-12-31T00:00:00+08:00")
        self.assertIn("星期三 23:59:59", system_tools.describe_time(before))
        self.assertIn("星期四 00:00:00", system_tools.describe_time(after))
        self.assertIn("UTC+08:00", system_tools.describe_time(after))

    def test_naive_time(self) -> None:
        """Reject an unspecified timezone."""
        with self.assertRaises(ValueError):
            system_tools.describe_time(datetime(2026, 12, 30))

    def test_registered_tools(self) -> None:
        """All handlers and descriptions are sent in the model handshake."""
        payload = _build_session(True, TOOLS, PROMPT)["payload"]
        names = [tool["function"]["name"] for tool in payload["system"]["tools"]]
        self.assertEqual(set(names), set(actions.LABELS) | {"cancel_task"})
        self.assertEqual(len(names), len(set(names)))
        self.assertIn("get_local_time", names)

    def test_invalid_commands(self) -> None:
        """No arbitrary command, path or protocol may be passed as a settings URI."""
        with self.assertRaises(ValueError):
            system_tools.open_settings("file:///unknown", threading.Event())
        with self.assertRaises(ValueError):
            actions.validate("set_volume", {"percent": 101})
        with self.assertRaises(ValueError):
            actions.validate("window_state", {"app": "Editor", "action": "delete"})


class DispatcherTests(IsolatedAsyncioTestCase):
    """Exercise production handlers with non-executing transports."""

    async def asyncSetUp(self) -> None:
        """Start a local dispatcher with no transport or model."""
        self.tasks = actions.Tasks(AsyncMock(), AsyncMock(), Mock())

    async def asyncTearDown(self) -> None:
        """Release the worker pool."""
        await self.tasks.close()

    async def test_clock_during_approval(self) -> None:
        """An unrelated action holding the desktop lock must not block time."""
        async with self.tasks.lock:
            await self.tasks.handle(dict(type="tool", id="clock", name="get_local_time", arguments={}))
            await asyncio.wait_for(asyncio.gather(*self.tasks.work), 1)
        receipt = json.loads(self.tasks.client.result.await_args.args[1])
        self.assertIn("UTC", receipt["observation"])
        self.assertEqual("done", receipt["status"])

    async def test_menu_alias(self) -> None:
        """Natural app names and the explicit tool dispatch the same shell action."""
        with patch.object(actions.shell_tools, "open_start_menu", return_value="visible") as launch:
            for name, arguments in [("open_start_menu", {}), ("open_app", {"app": "Win菜单"})]:
                job = actions.Step("menu", name, arguments, 1)
                self.assertEqual(await self.tasks.perform(job), "visible")
            self.assertEqual(launch.call_count, 2)

    async def test_no_start_on_inspection(self) -> None:
        """A background request must never enter the launch path."""
        with patch.object(actions.shell_tools, "resolve_or_launch") as launch, \
             patch.object(actions.attached_window, "resolve_window", side_effect=ValueError("absent")), \
             patch.object(actions.attached_window, "application_names", return_value=""):
            with self.assertRaises(ValueError):
                await self.tasks.perform(actions.Step("view","inspect_window",{"app":"Editor"},1))
            launch.assert_not_called()


if __name__ == "__main__":
    main()
