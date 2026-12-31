"""Bounded offline search checks, no browser or network."""
import unittest
from threading import Event
from unittest.mock import AsyncMock,patch
from backend.background_search import SearchSession,parse_results,relevant_hits

FEED=b"""<rss><channel>
<item><title>MiniCPM</title><link>https://github.com/OpenBMB/MiniCPM</link><description>OpenBMB</description></item>
<item><title>Copy</title><link>https://github.com/OpenBMB/MiniCPM</link></item>
<item><title>Local</title><link>http://localhost/</link></item>
</channel></rss>"""


class SearchTests(unittest.IsolatedAsyncioTestCase):
    def test_relevance(self) -> None:
        hits=parse_results(FEED)
        self.assertEqual(len(hits),1)
        self.assertEqual(relevant_hits("RTX 3080",hits),[])
        self.assertEqual(relevant_hits("MiniCPM",hits),hits)

    async def test_isolation(self) -> None:
        session=SearchSession()
        with patch("backend.background_search.download_feed",AsyncMock(return_value=FEED)):
            self.assertIn("MiniCPM",await session.search("OpenBMB",Event()))
        with self.assertRaises(ValueError):
            await SearchSession().read(1,Event())
        with patch("backend.background_search.fetch_document",AsyncMock(return_value=b"<script>fake</script><p>source</p>")):
            reply=await session.read(1,Event())
            self.assertIn("source",reply)
            self.assertNotIn("fake",reply)

    async def test_cancellation(self) -> None:
        session=SearchSession()
        stop=Event()
        stop.set()
        with patch("backend.background_search.download_feed",AsyncMock(return_value=FEED)):
            with self.assertRaises(InterruptedError):
                await session.search("MiniCPM",stop)
        self.assertFalse(session.hits)
