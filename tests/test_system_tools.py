"""Clock, routing and cancellation checks. O(tool count), no live UI input."""
import asyncio
import json
import threading
from datetime import datetime
from unittest import TestCase, IsolatedAsyncioTestCase, main
from unittest.mock import AsyncMock, Mock, patch

from backend import actions
from backend import system_tools
from backend.omni_client import _build_session
from backend.tools_omni import PROMPT, TOOLS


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

    async def test_menu_executes_without_decision(self) -> None:
        """An ordinary menu request goes to dispatch even with legacy preview text."""
        self.tasks.surface = AsyncMock()
        self.tasks.surface.app = "Editor"
        self.tasks.surface.approve_reason.return_value = "MenuItem 终端"
        self.tasks.surface.perform.return_value = "已核实状态变化"
        job = actions.Step("test","uia_action",{"label":"终端","purpose":"打开终端面板"},1)
        result = await asyncio.wait_for(self.tasks.perform(job),1)
        self.assertEqual(result,"已核实状态变化")
        self.tasks.surface.perform.assert_awaited_once()
        self.tasks.client.notify.assert_not_awaited()
        self.assertEqual([call.args[0]["state"] for call in self.tasks.socket.send_json.await_args_list],["running"])

    async def test_cancel_during_binding(self) -> None:
        """Cancellation is still respected between binding and execution."""
        self.tasks.surface = AsyncMock()
        self.tasks.surface.app = "Editor"
        job = actions.Step("test","uia_action",{"label":"终端","purpose":"打开终端面板"},1)
        self.tasks.surface.approve_reason.side_effect = lambda *_: job.abort()
        with self.assertRaises(InterruptedError):
            await self.tasks.perform(job)
        self.tasks.surface.perform.assert_not_awaited()

    async def test_no_wait_for_web_click(self) -> None:
        """DOM location is still captured even when no approval is emitted."""
        self.tasks.browser = AsyncMock()
        job = actions.Step("test","web_click",{"x":9,"y":14,"purpose":"查看"},1)
        await self.tasks.prepare_web(job)
        self.tasks.browser.click_label.assert_awaited_once()
        self.tasks.socket.send_json.assert_not_awaited()

    async def test_no_wait_for_file_action(self) -> None:
        """The file preflight and execution stages share their prepared request."""
        job = actions.Step("test","create_folder",{"path":"桌面","name":"例子"},1)
        with patch.object(actions.file_tools,"approve_reason",return_value="预览") as prepare, \
             patch.object(actions.file_tools,"perform",return_value="ok") as execute:
            self.assertEqual(await asyncio.wait_for(self.tasks.perform(job),1),"ok")
            self.assertIs(prepare.call_args.args[1], execute.call_args.args[1])
            self.tasks.client.notify.assert_not_awaited()

    async def test_clock_during_operation(self) -> None:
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
