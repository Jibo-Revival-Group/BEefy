"""Sentence matching for BEefy's NLU fall-through: nearest example phrase by all-minilm embeddings."""
from __future__ import annotations

import asyncio
import json
import os

# One BLAS thread: a per-core matvec pool starved live ASR in testing. Must precede the numpy import.
os.environ.setdefault("OPENBLAS_NUM_THREADS", "1")
import numpy as np  # noqa: E402

EMBED_URL = "http://localhost:11434/api/embed"
MODEL = "all-minilm:33m"
# Ollama CPU threads per embedding; more than 2 slowed concurrent ASR.
THREADS = 2
MAX_TEXT = 500


def load_bank(path) -> list[tuple[str, str]]:
    """`label: phrase; phrase` lines (labels may contain a colon, e.g. mim:X); `#` comments. Returns (phrase, label) pairs."""
    pairs = []
    for line in open(path, encoding="utf-8"):
        if not line.strip() or line.startswith("#"):
            continue
        label, _, phrases = line.partition(": ")
        if not phrases.strip():
            raise ValueError(f"Bank line without phrases: {label}")
        pairs += [(p.strip().lower(), label.strip()) for p in phrases.split(";") if p.strip()]
    if not pairs:
        raise ValueError("Empty NLU bank")
    return list(dict.fromkeys(pairs))


class NluIndex:
    def __init__(self, labels: list[str], matrix):
        self.labels = labels
        self.matrix = matrix

    @staticmethod
    async def embed(session, texts: list[str]):
        payload = {"model": MODEL, "input": texts, "truncate": True, "keep_alive": -1, "options": {"num_thread": THREADS}}
        async with session.post(EMBED_URL, data=json.dumps(payload), headers={"Content-Type": "application/json"},
                                allow_redirects=False) as response:
            if response.status != 200:
                raise ValueError("Embedding request failed")
            vectors = np.asarray((await response.json(content_type=None))["embeddings"], dtype=np.float32)
        if vectors.shape[0] != len(texts):
            raise ValueError("Embedding count mismatch")
        return vectors / np.linalg.norm(vectors, axis=1, keepdims=True)

    @classmethod
    async def build(cls, session, path) -> "NluIndex":
        pairs = load_bank(path)
        rows = [await cls.embed(session, [p for p, _ in pairs[i:i + 64]]) for i in range(0, len(pairs), 64)]
        return cls([label for _, label in pairs], np.vstack(rows))

    async def match(self, session, text: str) -> tuple[str, float]:
        scores = self.matrix @ (await self.embed(session, [text.lower()]))[0]
        best = int(np.argmax(scores))
        return self.labels[best], round(float(scores[best]), 4)


class Nlu:
    """Owns the index and HTTP session; requests fail fast until the index is built."""

    def __init__(self, bank_path: str):
        self.bank_path = bank_path
        self.index: NluIndex | None = None
        self.session = None

    async def start(self, log):
        import aiohttp
        self.session = aiohttp.ClientSession(trust_env=False, timeout=aiohttp.ClientTimeout(total=60))
        delay = 2.0
        while self.index is None:
            try:
                self.index = await NluIndex.build(self.session, self.bank_path)
                log.info("NLU bank ready examples=%s", len(self.index.labels))
            except asyncio.CancelledError:
                raise
            except Exception as error:  # Ollama may still be starting; ASR is unaffected.
                log.warning("NLU bank not ready (%s); retrying", type(error).__name__)
                await asyncio.sleep(delay)
                delay = min(60.0, delay * 2)

    async def match(self, text: str, timeout: float) -> tuple[str, float]:
        if self.index is None:
            raise LookupError("unavailable")
        async with asyncio.timeout(timeout):
            return await self.index.match(self.session, text)
