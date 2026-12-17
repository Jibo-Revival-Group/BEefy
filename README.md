# BEefy

> **Part of [5x1](https://www.5x1.com), the free public Jibo server and the easiest and quickest way for beginners to revive Jibo: unlike other services, there is no account to set up, and no self-hosting.** BEefy is the conversation server that answers “Hey Jibo”.
> New to Jibo revival? Start with [How do I revive my Jibo?](https://www.5x1.com/revive-jibo.html) and the [setup guide](https://jibo.guide). See also [Is 5x1 safe?](https://www.5x1.com/is-5x1-safe.html) and the [privacy policy](https://www.5x1.com/privacy.html).
> **Free forever:** 5x1's hosted services will stay free, with every feature included: no subscription, no paid tier and no account. The free AI in Agent Mode has a fair-use limit (50 requests per 30 minutes per robot) so the servers can stay free for everyone.

BEefy is the conversation server a Jibo connects to. There is no account, no portal, and no Docker setup. A robot opens the hub socket, BEefy transcribes with Sherpa, and the Hey Jibo path answers.

Optional [BEefyER](BEefyER/README.md) offloads realtime speech recognition to a
home Linux server running Nemotron Streaming, with authenticated outbound
connections and automatic local ASR fallback.

The other BE repos are the rest of that system:

- BEach points a running robot at this server and at BEaker
- BEetle writes the same hub and OTA credentials when it flashes
- BEaker serves BEam and BEnch updates
- BEam is the on-robot skills those replies hand off to
- BEnch is the services image the client comes from

The hub robots use is `api.5x1.com:443`. This process listens on port 24667 behind that proxy. Updates are `http://joap.5x1.com:80`.

## Run

```bash
env \
  OpenJibo__State__Backend=Sqlite \
  OpenJibo__State__PersistencePath=/var/lib/5x1/cloud-state.json \
  OpenJibo__Stt__EnableStreamingSherpa=true \
  OpenJibo__Stt__EnableLocalWhisperCpp=false \
  OpenJibo__Stt__EnableWhisperServer=false \
  CONTAINER_APP_REVISION=5x1 \
  OpenJibo__Deployment__Mode=managed \
  OpenJibo__PersonalMemory__Backend=Sqlite \
  OpenJibo__PersonalMemory__PersistencePath=/var/lib/5x1/personal-memory.json \
  ASPNETCORE_URLS=http://0.0.0.0:24667 \
  dotnet run \
  --project src/Jibo.Cloud/dotnet/src/Jibo.Cloud.Api/Jibo.Cloud.Api.csproj \
  --no-launch-profile
```

The two whisper lines keep a Sherpa-only server: without them, Production settings expect whisper.cpp and ffmpeg under `/usr/bin` and startup fails if they're missing (see the [self-hosted runbook](docs/self-hosted-runbook.md)). Those environment names stay as they are so an existing launch keeps working. `OpenJibo__Deployment__Mode=managed` does not turn on a separate product tier. Sqlite files stay at the paths above.

`GET /health` returns `ok: true` with the service name and version. Hub sockets are `/v1/listen`, `/listen`, `/v1/proactive`, and `/proactive`, with or without a token. The HTTP `X-Amz-Target` calls the robot already makes stay on this same port; `Update_*` calls are forwarded to BEaker at `joap.5x1.com`. A `.env` file in the repo root is loaded at startup (see `.env.example`).

## Hey Jibo

On BEam robots with the Agent Mode skill installed, say “Hey Jibo, let's chat,”
“let's have a conversation,” “AI mode,” or “agent mode.” Configure the provider,
key, endpoint where needed, and model in **BEacon → Etc → Agent Mode**. BEefy
returns transcription only for `agent/conversation` listens; the robot calls
the LLM directly and keeps its API key local. The built-in Free provider is the
exception: its chat goes to BEefy's `/api/agent/free/chat`, which answers with
Claude through Anthropic's API (see [Free Agent](docs/free-agent.md)). Deploy the
BEam skill before enabling these launch routes. Conversation turns do not run
ordinary commands.

Conversations run entirely in .NET. The managed grammar matcher and native handlers use embedded, revision-pinned text resources; Node, npm, and localhost helper services are unnecessary. Existing provider configuration and personal data stores continue to work. See [native command coverage and hardware checks](docs/native-conversation.md).

On an updated BEam robot, say “Hey Jibo, play Yes I'm A Mess” or “play Yes I'm A Mess by AJR” to launch the built-in online music player. Specific song requests carry the title and optional artist to `@be/music`; JiboTube is not required. Deploy the BEam music skill before enabling this BEefy version.

Say “Hey Jibo, sing me a song” for the original Twinkle Twinkle performance.
“Sing a Christmas song” chooses from all seven original holiday song MIMs:
Jingle Bells, Frosty the Snowman, Rudolph, Winter Wonderland, Santa Claus Is
Coming to Town, Feliz Navidad, and Dreidel. You can request one by name, such as
“Hey Jibo, sing Rudolph”, or say “sing all the Christmas songs” for the repertoire.
All are available throughout the year; original seasonal comments are preserved.
These are short performances, not full songs. Imported MIM markup and prompt IDs
are preserved and play as short native SLIMs within the robot TTS limit. No song
download or API key is required; robot audio verification is still needed.

## Speech and NLU tuning

Jev can classify unknown intents after the existing NLU, using independent
`OPENJIBO_JEV_*` endpoint, key and model settings. It is disabled until configured.
Jev matches are cached by exact transcript in server RAM for six hours from the
API result, shared across turns and cleared on restart. Unknown results are cached
only when every leaf group selects Unknown with confidence strictly above 95%.
Errors, incomplete answers, and matches below the configured threshold are not cached.
Sherpa supports configurable greedy or bounded beam decoding; greedy remains the
default until real recordings meet the accuracy and 200 ms latency gates. See
[configuration, evaluation and rollback](docs/asr-jev-evaluation.md).
