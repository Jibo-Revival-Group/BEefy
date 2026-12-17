# BEefyER worker protocol v1

Transport: authenticated WSS at `/beefyer/connect`. BEefyER initiates the
connection with `Authorization: Bearer <shared secret>`. One worker is admitted
per BEefy process. Each JSON message includes `version: 1`, `type`, and
`generation`. BEefy creates a fresh generation for each connection.

| Direction | Type | Additional fields / meaning |
| --- | --- | --- |
| BEefy → worker | `hello` | Announces the connection generation. |
| Worker → BEefy | `ready` | `model`, `capacity`, optional `threads`, `rightContext`, `independentEndpointing`; sent once, after loaded-model readiness. |
| BEefy → worker | `ping` | Application heartbeat every second. |
| Worker → BEefy | `pong` | Answers heartbeat while inference runs independently. |
| BEefy → worker | `start` | `streamId`, `sessionId`, `turnId`, `sequence: 0`, `sampleRate: 16000`, `endpointMs`, `maxSpeechSeconds`, optional `hints` string array. |
| Worker → BEefy | `partial` | Turn identity, `sequence`, `text`: full provisional turn text, including committed speech segments. |
| Worker → BEefy | `endpoint` | Same fields; an acoustic segment completed. BEefy decides whether the robot turn is complete. |
| Worker → BEefy | `speech_started` | Turn identity, `sequence`; clear an acoustic endpoint latch when speech resumes. |
| Worker → BEefy | `progress` | Turn identity, `sequence`, processing counters; silence updates preserve the endpoint latch. |
| BEefy → worker | `finish` | Turn identity and the last audio sequence; drain inference after all earlier audio. |
| Worker → BEefy | `final` | Turn identity, matching finish `sequence`, completed full-turn `text`. |
| BEefy → worker | `cancel` | Turn identity and last sequence; release the stream without executing a transcript. |
| Worker → BEefy | `error` | Turn identity, `sequence`, sanitized `code`; abandon the remote attempt. |

Turn identity fields are repeated on all per-turn JSON messages. `streamId` is a
unique 32-character lowercase hexadecimal UUID. Native model connections are
independent for each stream. The audio sequence starts at 1 and increases by
exactly 1 per packet. Result sequences identify the most recent audio accepted
by the streaming pipeline, not a promise that every sample has been processed.
Inference events also carry `audioSeconds`, `processedSeconds`, and
`backlogSeconds` for measurement. `progress` events use the same
identity/sequence checks as transcription events.

Binary WebSocket messages contain:

| Offset | Bytes | Value |
| --- | --- | --- |
| 0 | 16 | Stream UUID bytes, in the same order as decoding its hex string. |
| 16 | 8 | Signed 64-bit little-endian audio sequence. |
| 24 | remaining | Signed 16-bit little-endian, mono 16 kHz PCM. |

Audio packets contain at most 100 ms of samples. All queues are bounded; the
worker does not block control-message handling while inference is busy. A
BEefy outgoing queue overflow aborts the connection so unsent cancellations
cannot leave orphan inference streams consuming capacity.

BEefy rejects protocol/generation mismatches. Results for removed streams are
ignored. Per-stream session/turn mismatches, sequence regression, or unexpected
finals abandon that remote attempt. Worker sequence gaps or capacity exhaustion
produce per-turn errors. A final result must match the finish sequence. A fresh
connection never takes over an already running local turn.

Native `.completed` events represent individual speech segments. The worker
accumulates them until BEefy sends `finish`, then sends exactly one `final` after
the native `input_audio_buffer.committed` acknowledgement. Resetting BEefy's
endpoint latch never discards recognized words. If BEefy defers a turn after
draining it and receives more audio, that turn switches to retained-audio local
ASR instead of attempting to reuse a finished native stream.

With `independentEndpointing=true`, Silero owns acoustic endpoints. A speech end
flushes one native segment immediately; its commit acknowledgement updates the
full transcript and endpoint latch without sending a turn `final`. An incomplete
command can resume on the same worker connection. `speech_started` clears that
latch. BEefy does not substitute transport gaps or byte-density silence for a
working independent detector. Firmware EOS, completeness checks and hard listen
limits remain in force.

## Optional chat extension

BEefy's Free Agent no longer uses this extension: it answers with Claude through
Anthropic's API (see [docs/free-agent.md](../docs/free-agent.md)). The worker
still implements it and BEefy's broker keeps the relay code
(`BeefyErBroker.ChatAsync`, exercised only by tests), but no BEefy request path
sends `chat_start`.

This is an additive protocol-v1 extension on the same authenticated outbound
WSS connection. Every chat envelope includes `version: 1` and the connection's
`generation`. Only `BEEFYER_CHAT_ENABLED=true` enables the worker capability;
only then does `ready` add `chatModel: "gemma3:4b"` and `chatCapacity: 1`.
Chat capacity is independent of ASR capacity.

| Direction | Type | Additional fields |
| --- | --- | --- |
| BEefy → worker | `chat_start` | `requestId`, `messages` |
| Worker → BEefy | `chat_result` | `requestId`, `text` |
| Worker → BEefy | `chat_error` | `requestId`, sanitized `code` |
| BEefy → worker | `chat_cancel` | `requestId` |
| Worker → BEefy | `chat_cancelled` | `requestId` |

`requestId` is exactly 32 lowercase hexadecimal characters. Accepted request
IDs must not be reused within a generation, even after cancellation or completion.
At most 4,096 accepted chat identities are retained per connection. At the
bound, every well-formed `chat_start` returns `busy` without starting inference
or closing the shared ASR connection, including attempts to reuse an accepted ID.
Identities are never evicted. Chat remains unavailable until a fresh connection
and generation; schedule a worker restart only during explicit maintenance when
interrupting ASR is acceptable. Below the bound, malformed/reused identities,
extra cancellation fields and protocol/generation mismatches terminate the
connection. A cancellation for an unknown or completed
well-formed ID is harmless and produces no reply. An active canceled task sends
`chat_cancelled` only after its HTTP cleanup completes and its worker slot is
released. A result or error may already be in flight instead. BEefy quarantines
the chat slot until a matching terminal frame or connection teardown; an
unacknowledged cancellation never tears down the shared ASR connection.

A start envelope has exactly the five documented fields (`version`, `generation`,
`type`, `requestId`, `messages`), with serialized UTF-8 wire size **at most 32,000
bytes**, including all envelope fields/JSON whitespace. Its history contains
**1–22 messages**, each exactly `{role, content}` with nonblank string content.
An optional single initial `system` message is followed by alternating `user`
and `assistant` messages; the first non-system and final message must be `user`.
No tools, images, URL/model overrides or other fields are accepted.

Invalid histories, extra fields and oversized starts return `invalid_request`;
disabled chat returns `chat_disabled`. A valid different request while the slot
is occupied returns `busy`. A rejected invalid/busy start does not claim a slot
or consume an accepted-request ID. HTTP errors (including redirects), invalid
JSON/response shapes, blank/non-string/oversized replies or connection failures
return `inference_failure`; the total **120-second** deadline returns `timeout`.
Errors contain no upstream error messages. The complete HTTP response body is
bounded to 65,536 bytes before JSON decoding. A successful reply is at most
**12,000 characters**, and its complete serialized result envelope is at most
**65,536 UTF-8 bytes**; replies are rejected, never silently truncated. Escaped
control characters/non-ASCII characters may hit the frame bound first. All
outgoing frames share the 65,536-byte bound; overflow terminates the connection.

The worker POSTs only to `http://localhost:11434/api/chat`, using exactly
`{model: "gemma3:4b", messages: [...], stream: false}`. Redirects and environment
HTTP proxies are disabled. There is no cloud/public fallback. Request tasks are
asynchronous: heartbeat, cancellation and ASR continue while chat waits. A slot
remains occupied until HTTP cleanup completes, including after repeated cancels.
Disconnect cancels and awaits all generation-owned chat tasks before reconnect;
no task is transferred to a successor connection. Closing the HTTP client is
not a guarantee about the timing of Ollama's server-side compute cancellation.

## Optional NLU sentence-matching extension

With `BEEFYER_NLU_BANK=/opt/BEefyER/nlu-bank.txt`, `ready` adds `nlu: true` and
the worker embeds every bank phrase once at start through the local Ollama
(`all-minilm:33m`, `num_thread: 2`, `/api/embed` on localhost:11434) and keeps
the vectors in memory. BEefy asks only for turns its local NLU sent to chat.

| Direction | Type | Additional fields |
| --- | --- | --- |
| BEefy → worker | `nlu` | `requestId` (32 lowercase hex), `text` (≤ 500 characters) |
| Worker → BEefy | `nlu_result` | `requestId`, `intent` (nearest example's label, `none` = known out-of-scope), `score` (cosine similarity) |
| Worker → BEefy | `nlu_error` | `requestId`, `code`: `unavailable` (bank not built yet), `rejected` (empty/long text or 4 requests in flight), `timeout` (1 s) |

Replies use the chat side queue, so a full queue never fails ASR. BEefy waits
`NluTimeout` (300 ms), accepts a label only at or above `NluMinScore` (0.84)
and only if it is a catalog intent (`mim:<MIM>` = that scripted line), and
otherwise keeps today's chat fall-through. Text is never logged.
