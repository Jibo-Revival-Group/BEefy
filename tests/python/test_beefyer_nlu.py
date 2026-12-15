"""Offline NLU (sentence matching) protocol tests; only a loopback fake embedding server."""
import asyncio
import json
import pathlib
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[2] / "BEefyER"))
import nlu
from worker import Config, WorkerConnection
from test_beefyer import FakeBeefy
from aiohttp import ClientSession, web

BANK = pathlib.Path(__file__).resolve().parents[2] / "BEefyER" / "nlu-bank.txt"
# Fake 3-d "embeddings": a phrase's vector is chosen by keyword so nearest-neighbour results are predictable.
AXES = {"dance": [1, 0, 0], "time": [0, 1, 0]}


def vector(text):
    return next((v for word, v in AXES.items() if word in text), [0, 0, 1])


class NluTests(unittest.IsolatedAsyncioTestCase):
    async def fake_ollama(self):
        self.requests = []
        async def embed(request):
            body = await request.json()
            self.requests.append(body)
            return web.json_response({"embeddings": [vector(t) for t in body["input"]]})
        app = web.Application()
        app.router.add_post("/api/embed", embed)
        runner = web.AppRunner(app, access_log=None)
        await runner.setup()
        site = web.TCPSite(runner, "127.0.0.1", 0)
        await site.start()
        self.addAsyncCleanup(runner.cleanup)
        patcher = patch("nlu.EMBED_URL", f"http://127.0.0.1:{site._server.sockets[0].getsockname()[1]}/api/embed")
        patcher.start()
        self.addCleanup(patcher.stop)

    def owner(self, matcher=None):
        config = Config("wss://example.invalid/beefyer/connect", "s" * 43, start_runtime=False)
        return WorkerConnection(config, FakeBeefy(), "generation", nlu=matcher)

    def test_shipped_bank_parses(self):
        pairs = nlu.load_bank(BANK)
        self.assertGreater(len(pairs), 400)
        self.assertTrue(all(p == p.lower() and p for p, _ in pairs))
        labels = {label for _, label in pairs}
        self.assertIn("none", labels)
        self.assertIn("mim:RA_JBO_ShowSnowglobe", labels)
        self.assertTrue(all(" " not in label for label in labels))

    async def test_nearest_example_wins_with_limited_threads(self):
        await self.fake_ollama()
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        bank = pathlib.Path(folder.name) / "bank.txt"
        bank.write_text("dance: dance for me; do a dance\ntime: what time is it\nnone: who is that\n")
        async with ClientSession() as session:
            index = await nlu.NluIndex.build(session, bank)
            self.assertEqual(await index.match(session, "Could You DANCE"), ("dance", 1.0))
            self.assertEqual((await index.match(session, "what's the time"))[0], "time")
        self.assertTrue(all(r["options"]["num_thread"] == nlu.THREADS and r["model"] == "all-minilm:33m" for r in self.requests))

    async def test_request_gets_result_on_side_queue(self):
        class Matcher:
            async def match(self, text, timeout):
                return "dance", 0.91
        owner = self.owner(Matcher())
        owner.start_nlu({"version": 1, "generation": "generation", "type": "nlu", "requestId": "a" * 32, "text": "dance"})
        frame = json.loads(await asyncio.wait_for(owner.chat_outgoing.get(), 2))
        self.assertEqual((frame["type"], frame["requestId"], frame["intent"], frame["score"]), ("nlu_result", "a" * 32, "dance", 0.91))

    async def test_unready_index_or_timeout_answers_with_error(self):
        owner = self.owner(nlu.Nlu("unused"))  # index not built yet
        owner.start_nlu({"version": 1, "generation": "generation", "type": "nlu", "requestId": "b" * 32, "text": "dance"})
        self.assertEqual(json.loads(await asyncio.wait_for(owner.chat_outgoing.get(), 2))["code"], "unavailable")
        class Slow:
            async def match(self, text, timeout):
                async with asyncio.timeout(0.01):
                    await asyncio.sleep(1)
        owner = self.owner(Slow())
        owner.start_nlu({"version": 1, "generation": "generation", "type": "nlu", "requestId": "c" * 32, "text": "dance"})
        self.assertEqual(json.loads(await asyncio.wait_for(owner.chat_outgoing.get(), 2))["code"], "timeout")

    async def test_disabled_nlu_and_full_queues_never_fail_asr(self):
        owner = self.owner()
        for _ in range(128):
            owner.send("chat_error", requestId="b" * 32, code="busy")
        owner.start_nlu({"version": 1, "generation": "generation", "type": "nlu", "requestId": "d" * 32, "text": "dance"})
        self.assertFalse(owner.failed.is_set())
        with self.assertRaises(ValueError):
            owner.start_nlu({"version": 1, "generation": "generation", "type": "nlu", "requestId": "bad", "text": "x"})


if __name__ == "__main__":
    unittest.main()
