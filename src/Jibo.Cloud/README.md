# Jibo.Cloud

## Summary

`Jibo.Cloud` is the replacement cloud layer for BEefy.

Its job is to restore the hosted services that physical Jibo devices still expect, while also becoming the bridge into a modern .NET runtime and future capabilities.

Status (Dec 2026): the `.NET` server is the production cloud. `api.5x1.com` runs it directly as a
Release build on a single Linux host with SQLite state (`OpenJibo:State:Backend=Sqlite`, the default),
not on Azure or Docker. The Azure, Node and recovery sections below are the original plan and remain
for reference; robots reach 5x1 through BEach or BEetle rather than DNS interception.

## Current Strategy

The project is deliberately split into two roles:

- `node/`
  Reverse-engineering oracle, discovery server, fixture source, and rapid protocol lab.
- `dotnet/`
  Stable hosted implementation intended for Azure deployment and long-term maintenance.

The Node server remains valuable, but it is no longer the target production architecture.

## First Production Goal

The first milestone is a stable hosted cloud that can support:

- token and session issuance
- account and robot identity flows needed for startup
- required HTTPS `X-Amz-Target` operations
- required WebSocket listen and proactive flows
- basic media and update metadata handling
- normalized handoff into BEefy runtime contracts

## Hosting Direction

The original hosted deployment target was Azure (templates remain under `infra/azure/`):

- Azure App Service with WebSockets enabled
- Azure SQL as the system of record
- Azure Blob Storage for upload and update artifacts
- Azure Key Vault for secrets and certificates
- Application Insights for telemetry and diagnostics

Human-facing entry points will live on domains such as:

- `api.5x1.com`
- `openjibo.ai`

Robot traffic may still arrive using legacy hostnames routed to the BEefy service. The managed deployment also binds `open-jibo.jibo.pro` and `open-jibo-socket.jibo.pro` for the equal-length native server-library compatibility patch; these route directly to the API and notification socket handlers rather than redirecting signed or WebSocket traffic.

## Azure Storage Wiring Sample

For local or hosted Blob-backed persistence, use the Azure sample config in:

- [appsettings.AzureBlob.sample.json](dotnet/src/Jibo.Cloud.Api/appsettings.AzureBlob.sample.json)

It shows the expected keys for:

- `OpenJibo:State:Backend`
- `OpenJibo:State:ConnectionString`
- `OpenJibo:PersonalMemory:Backend`
- `OpenJibo:PersonalMemory:ConnectionString`
- `OpenJibo:Media:Backend`
- `OpenJibo:Media:ConnectionString`

The connection string can also come from:

- `OPENJIBO_STATE_STORAGE_CONNECTION_STRING`
- `OPENJIBO_PERSONAL_MEMORY_STORAGE_CONNECTION_STRING`
- `OPENJIBO_MEDIA_STORAGE_CONNECTION_STRING`

For a real storage account, swap `UseDevelopmentStorage=true` with your Azure Storage connection string.

## Local Startup Note

For the practical local run guide, including `.NET`, Node, and Playground, start with:

- [Local BEefy Cloud Quickstart](../../docs/local-cloud-quickstart.md)

To run the API with the Blob-backed sample config in Visual Studio or `dotnet run`, choose the
`Jibo.Cloud.Api.AzureBlob` launch profile.

The test project also has a matching `Jibo.Cloud.Tests.AzureBlob` profile so the smoke test can use
the same environment-variable shape when you run it from an IDE.

Equivalent environment variables:

```powershell
$env:OpenJibo__State__Backend = "AzureBlob"
$env:OpenJibo__State__ConnectionString = "UseDevelopmentStorage=true"
$env:OpenJibo__PersonalMemory__Backend = "AzureBlob"
$env:OpenJibo__PersonalMemory__ConnectionString = "UseDevelopmentStorage=true"
$env:OpenJibo__Media__Backend = "AzureBlob"
$env:OpenJibo__Media__ConnectionString = "UseDevelopmentStorage=true"
dotnet run --project dotnet/src/Jibo.Cloud.Api/Jibo.Cloud.Api.csproj
```

Replace `UseDevelopmentStorage=true` with your real storage account connection string when you move
from local emulation to Azure.

## Holiday Wiring

Holiday lists are now sourced from a live holiday provider (Nager.Date, `NagerDateHolidayCalendarProvider`)
and merged with loop-scoped custom holiday records.

The default country code is `US`, but you can override it with:

- `OpenJibo:Holiday:CountryCode`

If you later add custom holiday authoring, disabled records can be used to suppress a holiday for a
loop without removing the underlying system holiday source.

## Calendar Wiring

Calendar report output is now driven by a loop-scoped in-process provider.

The provider currently:

- reads persisted loop calendar events
- folds in birthday and holiday dates that already live in the loop-scoped holiday list
- returns a safe empty calendar view when nothing is scheduled

Update: per-person iCal feeds saved in BEacon now come first (`IcalCalendarReportProvider`, robot-scoped
feeds fetched over HTTPS). The loop-scoped provider above is the fallback when the speaker has no feed.

## Commute Wiring

Commute report output is now driven by a loop-scoped commute profile plus a provider seam.

The provider currently:

- reads persisted loop commute profiles
- returns a setup view when commute is missing or incomplete
- computes commute timing from the loop profile and the current clock
- keeps the personal report flow aligned with the stock `Commute_*` shape

Update: when `TOMTOM_API_KEY` is set and BEacon has saved a home and work address for the robot,
`TomTomCommuteReportProvider` answers with live TomTom routing and traffic delay (the voice-identified
speaker's job first). Otherwise the loop-profile provider above answers; it ignores the store's seeded
placeholder profile, so a robot with no commute gets the setup reply.

## Recovery Strategy

The first supported device path is:

```text
RCM + controlled DNS/TLS patching + hosted BEefy cloud
```

OTA remains important, but it is a later simplification layer after the hosted cloud is stable on real hardware.

## Supporting Docs

- [Protocol inventory](../../docs/protocol-inventory.md)
- [Support tiers](../../docs/support-tiers.md)
- [Device bootstrap path](../../docs/device-bootstrap.md)
