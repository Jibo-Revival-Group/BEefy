# Run BEefy

BEefy is started with `dotnet run`, not Docker. It needs the .NET 10 SDK (the API targets `net10.0`).

From the BEefy repo, create the data directory once (owned by the user that runs BEefy), then start it:

```bash
sudo mkdir -p /var/lib/5x1 && sudo chown "$USER" /var/lib/5x1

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

`curl http://localhost:24667/health` returns `{"ok":true,"service":"BEefy",...}` once it is up.

Speech uses Sherpa (`OpenJibo__Stt__EnableStreamingSherpa=true`); its model downloads to `App_Data/sherpa-models` in the repo on first use. Without `ASPNETCORE_ENVIRONMENT`, .NET runs as Production and loads `appsettings.Production.json`, which turns on whisper.cpp (`/usr/bin/whisper.cpp/...`) and `ffmpeg`; startup fails if those are missing, so the `EnableLocalWhisperCpp=false` and `EnableWhisperServer=false` lines keep a Sherpa-only server. Drop them only if whisper.cpp and ffmpeg are installed at those paths. Optional [BEefyER](../BEefyER/README.md) moves realtime speech recognition to another Linux machine, with Sherpa as the local fallback.

State stays in two Sqlite files under `/var/lib/5x1` (the `.json` paths above become `cloud-state.db` and `personal-memory.db`). `OpenJibo__Deployment__Mode=managed` keeps every robot's identity separate, which a server shared by several robots needs.

On 5x1's own host, robots reach this process through `api.5x1.com:443`, with HTTPS terminated by a reverse proxy in front of port 24667, and OTA stays on BEaker at `http://joap.5x1.com:80`. A self-hosted server needs the same shape: a proxy with a certificate your robots accept, forwarding to port 24667. If the proxy runs on another machine, trust its address with `OpenJibo__Hosting__TrustedProxies__0=<proxy-ip>`.

## Keys and optional services

BEefy reads a `.env` file from the repo root (next to `OpenJibo.slnx`) at startup; variables already set in the environment win. See [.env.example](../.env.example). Useful entries:

- `OPENJIBO_USER_ENCRYPT` and `OPENJIBO_USER_SALT`: encrypt stored user data. Set your own values before the first start and never change them, or the stored data can't be read.
- `OPENWEATHER_API_KEY`: weather.
- `TOMTOM_API_KEY`: commute traffic and "where's the closest ..." places ([commute](commute-architecture.md)).
- `OPENJIBO_SEARCH_BACKEND` (and `OPENJIBO_SEARCH_FALLBACK`): knowledge answers, e.g. Wolfram; `none` disables them.
- Free Agent (Claude): set `OpenJibo__Agent__Free__Enabled=true` and put your Anthropic API key in `/var/lib/5x1/anthropic-key` (mode 600). See [Free Agent](free-agent.md).

## Update

```bash
git pull origin main
```

Then stop BEefy and start it again with the same command; `dotnet run` rebuilds the changed code. The Sqlite files, `.env` and the files in `/var/lib/5x1` are kept.

Hey Jibo runs entirely in .NET with embedded grammar and dialog resources. No Node installation or helper services are required. See [native command coverage](native-conversation.md).
