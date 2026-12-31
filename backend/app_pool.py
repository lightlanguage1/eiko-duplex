"""Route existing-window calls in O(1) average time, with O(apps) workers and teardown."""

import asyncio
import contextvars
from backend import pointer
from concurrent.futures import ThreadPoolExecutor
from threading import Event
from typing import Callable, TypeVar

from backend.native_apps import check_cancel
from backend.workbench import Surface
from backend.attached_window import AttachedWindow, resolve_window, ensure_visible_content

Result = TypeVar("Result")


class SurfaceWorker:
    """Keep every native call on the thread that bound the existing HWND."""

    def __init__(self) -> None:
        """Allocate a lazy executor for one surface."""
        self.surface = Surface()
        self.executor = ThreadPoolExecutor(max_workers=1, thread_name_prefix="private-ui")

    async def invoke(self, operation: Callable[..., Result], *arguments: object) -> Result:
        """Forward the current frame sink without sharing contexts across requests."""
        context = contextvars.copy_context()
        loop = asyncio.get_running_loop()
        return await loop.run_in_executor(self.executor, context.run, operation, *arguments)

    async def close(self) -> None:
        """Queue cleanup behind any native call already in progress."""
        try:
            await asyncio.shield(self.invoke(self.surface.close))
        finally:
            self.executor.shutdown(wait=False)


class AppPool:
    """Keep the caller's serialized approval and execution flow on distinct window workers."""

    def __init__(self) -> None:
        """Allocate no native resources until the first request."""
        self._workers: dict[tuple[int, int], SurfaceWorker] = {}
        self._active: SurfaceWorker | None = None
        self._idle = SurfaceWorker()
        self._lock = asyncio.Lock()

    def clear_selection(self) -> None:
        """Drop the current target before resolving a new one. Do not close any window."""
        self._active = None

    @property
    def app(self) -> str:
        """Return the last successfully selected application."""
        return self._active.surface.app if self._active else ""

    @property
    def names(self) -> list[str]:
        """Return a copy in original launch order."""
        return [worker.surface.app for worker in self._workers.values()]

    @staticmethod
    def _capture(surface: Surface) -> str:
        """Read only the selected root on its owning thread. O(window pixels)."""
        space = surface.space
        if not space:
            return ""
        root = space.window()
        ensure_visible_content(root)
        bounds = space.rect(root)
        picture = pointer.render(root, bounds[2]-bounds[0], bounds[3]-bounds[1])
        return picture if space.window() == root and space.rect(root) == bounds else ""

    async def capture(self) -> str:
        """Skip busy workers. Do not queue screenshots behind a UI mutation."""
        worker = self._active
        if not worker or self._lock.locked():
            return ""
        picture = await worker.invoke(self._capture, worker.surface)
        return picture if worker is self._active and not self._lock.locked() else ""

    async def approve_reason(self, name: str, args: dict) -> str:
        """Check launch policy only for new processes and preserve prepared edit fields."""
        async with self._lock:
            if name == "open_app":
                return ""
            worker = self._active or self._idle
            return await worker.invoke(worker.surface.approve_reason, name, args)

    async def perform(self, name: str, args: dict, stop: Event) -> str:
        """Serialize selection changes and discard obsolete results."""
        async with self._lock:
            check_cancel(stop)
            if name == "open_app":
                return await self._select_app(args, stop)
            worker = self._active or self._idle
            receipt = await worker.invoke(worker.surface.perform, name, args, stop)
            check_cancel(stop)
            return receipt

    async def _select_app(self, args: dict, stop: Event) -> str:
        """Observe existing windows without relaunching or losing unsaved state."""
        self.clear_selection()
        if "hwnd" not in args["record"]:
            args["record"] = await asyncio.to_thread(resolve_window, args["record"]["name"])
        identity = (args["record"]["pid"], args["record"]["hwnd"])
        worker = self._workers.get(identity)
        if worker and isinstance(worker.surface.space, AttachedWindow):
            previous = worker.surface.space
            if not await worker.invoke(previous.is_live):
                self._workers.pop(identity)
                if worker is self._active:
                    self._active = None
                await worker.close()
                worker = None
        if worker is None:
            worker = SurfaceWorker()
            try:
                receipt = await worker.invoke(worker.surface.perform, "open_app", args, stop)
                check_cancel(stop)
            except (Exception, asyncio.CancelledError):
                await worker.close()
                raise
            self._workers[identity] = worker
        else:
            receipt = await worker.invoke(worker.surface.perform, "observe", {}, stop)
            check_cancel(stop)
            receipt = "已重新连接原窗口，未切换前台。" + receipt
        self._active = worker
        return receipt

    async def close(self) -> None:
        """Release all workers even on individual errors, leaving the pool reusable."""
        async with self._lock:
            workers = [self._idle, *self._workers.values()]
            self._workers.clear()
            self._active = None
            self._idle = SurfaceWorker()
            results = await asyncio.gather(*(worker.close() for worker in workers),
                                           return_exceptions=True)
            for result in results:
                if isinstance(result, BaseException):
                    raise result
