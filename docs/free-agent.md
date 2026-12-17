# Free Agent Mode — operator setup and limits

Free Agent requests use a dedicated anonymous HTTPS API route, not the legacy protocol dispatcher. No robot authentication or enrollment is required. Any caller can claim any robot ID, exhaust another robot's quota, or rotate IDs; quotas are abuse mitigation, not identity or authorization. Enable only if this exposure is acceptable. BEefy answers Free requests with Claude through Anthropic's Messages API, using the operator's Anthropic API key. The default model is `claude-sonnet-5-5`.

## Enablement and request

Set `OpenJibo__Agent__Free__Enabled=true` on a single BEefy instance. Example POST `/api/agent/free/chat` JSON:

```json
{"requestId":"0123456789abcdef0123456789abcdef","robotId":"robot-1","messages":[{"role":"user","content":"Hello"}]}
```

`robotId` is required, 1–128 UTF-16 code units, nonblank and without control characters; it is self-reported and spoofable. `requestId` is exactly 32 lowercase hexadecimal characters. Messages must alternate user/assistant and end with user; unknown and duplicate fields are rejected. HTTPS is required. Optional fields:

- `system`: the instructions (up to 8,000 characters). Without it, BEefy uses its built-in Jibo prompt.
- `context`: the per-robot, per-minute part (time, nickname, memory), sent apart from `system` so the shared instructions can be cached. `system` and `context` together are capped at 8,000 characters. Requires `system`.
- `image`: one base64 JPEG (up to 200,000 characters), attached to the last user message.

The reply is `{"requestId", "text", "model"}`, where `model` names the model that answered. The caller can't choose the model or the URL. `GET /api/agent/free/models` lists the model Free is using right now (BEacon shows it).

## Anthropic key and model

Put the Anthropic API key in `/var/lib/5x1/anthropic-key` (owner-readable only, e.g. mode 600) on the BEefy host. To use a different Claude model, write its ID (e.g. `claude-sonnet-5-5`) on one line to `/var/lib/5x1/free-agent-model`; without that file, or with an invalid ID, Free uses `claude-sonnet-5-5`. BEefy reads both files on every request, so a key rotation or model switch needs no restart or deploy. The paths can be changed with `OpenJibo__Agent__Free__KeyFile` and `OpenJibo__Agent__Free__ModelFile`.

Replies are capped at 1,024 output tokens. With `context`, the shared `system` text is sent with prompt caching, so repeated instructions cost less.

## Free-only quota

Only `/api/agent/free/chat` invokes the limiter. Each self-reported robot ID has 50 admissions per rolling 30 minutes, and each trusted client IP has 200 admissions per rolling hour. Either denial returns 429 with Retry-After; the two counters are charged atomically. An attacker can spoof or rotate robot IDs, and users sharing an IP share its quota. Other services and providers are not limited by this Free quota. The limit exists so the hosted servers can stay free forever for everyone.

The limiter and request-replay tombstones are process-local, bounded in-memory stores: default maximum 10,000 keys per quota dimension and 10,000 active replay IDs; replay IDs are keyed by canonical client IP and expire after two minutes. They reset on process restart and are not coordinated across replicas. **Run one BEefy API replica if the quota must be globally strict.** A multi-replica deployment requires shared atomic quota/replay state before enabling Free; a local in-memory limiter cannot promise cluster-wide limits.

Client IP comes from `HttpContext.Connection.RemoteIpAddress` after ASP.NET forwarded-header middleware. Configure only known/trusted ingress proxies; the endpoint does not trust a request-supplied `X-Forwarded-For`. Direct access from clients that can spoof the network source is outside the proxy's trust model.

## Security and failure behavior

- HTTPS only, strict bounded body, and per-IP request-ID replay rejection; there is no robot authentication.
- Each request has a 120-second deadline (110 seconds for the call to Anthropic). Errors come back only as sanitized codes: a missing key or an Anthropic error is `free_unavailable` (503/502), Anthropic rate limits or overload (429/529) are `free_busy` (503), and a timeout is `free_timeout` (504). No prompts, replies or credentials are written to application request logs by this route.
- Prompts, replies and images go to Anthropic, so Anthropic's data-retention terms apply to them. Check those terms and your API log/telemetry filters before offering Free to others.
- BEacon 3.1.9 and older only accept replies from the old local model, so they stop using Free until they update to BEacon 3.2.0 or newer.
