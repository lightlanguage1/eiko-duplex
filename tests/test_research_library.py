"""Local research integration. O(fixture size), no database or network needed."""
import unittest
from threading import Event
from unittest.mock import patch
import research_library as library


class ResearchTests(unittest.IsolatedAsyncioTestCase):
    def test_read_only(self) -> None:
        """Treat option-like query text as text; never accept a write operation."""
        self.assertEqual(library.command_arguments("knowledge_search",{"query":"--help"}),["ask","--","--help"])
        with self.assertRaises(ValueError):
            library.command_arguments("export",{})
        with self.assertRaises(ValueError):
            library.command_arguments("knowledge_page",dict(number=1,page=-1))

    def test_page(self) -> None:
        """Keep large document identifiers and preserve explicit page numbers."""
        query=library.command_arguments("knowledge_page",dict(number=5414,page=2))
        self.assertEqual(query,["ask","--","#5414/2"])

    @patch("research_library.run_reader")
    async def test_interrupt(self, reader: unittest.mock.Mock) -> None:
        """No subprocess may start for an already cancelled query."""
        stop=Event()
        stop.set()
        with self.assertRaises(InterruptedError):
            await library.query_library("research_journal",{"query":"最近"},stop)
        reader.assert_not_called()

    def test_limitations(self) -> None:
        """Results must not be separated from their experimental limits."""
        row=dict(number=42,date="2026",topic="KV",title="检查",result="可读",caveat="仅单轮",next="多轮")
        self.assertIn("仅单轮",library.format_journal([row],"kv"))
