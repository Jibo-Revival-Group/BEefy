# Jibo.Cloud.Node

Status (Dec 2026): historical reference. Production is the `.NET` server at `api.5x1.com`; robots reach it
through BEach or BEetle, not DNS interception. This folder now only holds `open-jibo-link.js`, the Jetstream
probe and the sanitized fixtures the `.NET` tests replay.

## Role

This folder contains the protocol oracle for BEefy.

The Node server is still the best place to:

- observe how a real Jibo talks to the cloud
- discover endpoints, payloads, headers, and timing
- validate hypotheses quickly against hardware
- produce sanitized fixtures for the .NET port

It is no longer the intended production runtime. `open-jibo-link.js` reads `FFMPEG_BIN`, `WHISPER_CPP_BIN`
and `WHISPER_MODEL` for its ASR tools.

## Local Startup

From the repo root:

```powershell
.\scripts\cloud\Start-OpenJiboNode.ps1 -Install
```

Manual equivalent:

```powershell
cd src\Jibo.Cloud\node
npm install
npm start
```

The Node oracle binds HTTPS on port `443` and expects `cert.pem` and `key.pem` in this folder.
Use the same certificate material that your controlled Jibo routing already trusts.

For the full local guide, including the current `.NET` cloud and Playground, see
[local-cloud-quickstart.md](../../../docs/local-cloud-quickstart.md).

## What Stays Here

- reverse-engineering work
- protocol discovery
- capture and replay fixture generation
- narrow experiments needed to unblock the .NET hosted cloud

## What Moves Out

- production hosting concerns
- long-term storage and deployment architecture
- hardened runtime orchestration
- Azure-facing operational concerns

Those belong in `../dotnet`.

## Current Capabilities

The prototype already demonstrates a meaningful slice of the old cloud:

- HTTPS API routing by `X-Amz-Target`
- WebSocket handling for Jibo communication paths
- token and session bootstrapping
- account, loop, robot, key, media, and update operations
- ASR-oriented audio handling with `ffmpeg` and `whisper.cpp`
- synthetic turn handling for greetings, time, jokes, and basic chat
- extensive request and WebSocket logging for protocol discovery

## Fixture Workflow

Use this implementation as the source of truth for replay fixtures.

- capture observed request and response pairs
- sanitize account ids, emails, tokens, hostnames, and secrets
- save fixtures under [fixtures](fixtures)
- use those fixtures to drive the .NET compatibility port

## Real Device Reality

Today, a real Jibo still needs a controlled environment to talk to this server.

That means:

- controlled router or DNS interception
- redirection of legacy Jibo hosts
- RCM/device modification for TLS or host validation where required

That reality is documented in [device-bootstrap.md](../../../docs/device-bootstrap.md). OTA is a future improvement path, not the current bootstrap dependency.

## Next Job

The main job of this folder now is to keep the .NET port honest.
