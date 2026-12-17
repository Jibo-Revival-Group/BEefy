# Commute Architecture

## Purpose

Commute is part of personal report parity and household-aware personality.

The original Jibo report-skill had a commute section that could speak about getting to work, leaving soon, or being too early or too late. In BEefy, that behavior now starts with a loop-scoped commute profile so we can stay faithful to stock behavior first and add richer routing later.

## Current Shape

The cloud now models commute as persisted loop data instead of a hardcoded reply.

The current pieces are:

- `CommuteProfileRecord`
- `ICommuteReportProvider`
- `TomTomCommuteReportProvider` (live travel time; wraps the profile-based provider below)
- `CloudStateCommuteReportProvider`
- `Person/ListCommute`
- `Person/UpsertCommute`
- `GetCommuteAddresses` / `SetCommuteAddress` / `ClearCommuteAddress` (BEacon's home address and each person's job, geocoded server-side with `TOMTOM_API_KEY`)

## Data Model

The commute profile is stored per loop and can optionally be tied to a person.

Typical fields include:

- `LoopId`
- `MemberId`
- `Mode`
- `WorkHour`
- `WorkMinute`
- `OriginName`
- `DestinationName`
- `TypicalDurationMinutes`
- `IsEnabled`
- `IsComplete`

The provider uses the loop-scoped profile to decide whether commute is ready, missing setup, or ready to render a spoken answer.

## Runtime Behavior

When `TOMTOM_API_KEY` is set and the robot has a saved home and job address, `TomTomCommuteReportProvider` answers with live TomTom travel time and traffic delay (routes cached for 2 minutes; transit uses driving times). It picks the work address of the voice-recognized speaker first (the speaker id from CONTEXT, shared with the calendar provider's `ReadSpeakerId`), then the job saved with the report's name, then the only saved job; with several jobs and nobody identified it uses the first saved job. Someone identified who has no job of their own gets the setup reply. The route starts from that person's own home when one is saved, else the household home. The work time still comes from the loop commute profile (default 8:30).

Without both addresses (or without a key) it falls back to the profile-based provider, which:

- reads the current loop from the request context
- loads the loop commute profile from cloud state
- uses the profile plus current time to compute minutes until work
- merges in same-day calendar pressure when a calendar event exists before the commute window
- returns a safe setup response when the commute profile is missing or incomplete (the default loop's seeded placeholder profile counts as missing)

## Personal Report Integration

Personal report uses the commute provider as a section in the broader household report.

That means the report can now speak in the familiar Jibo shape:

- weather
- calendar
- commute
- news

## Next Gaps

The current commute provider is intentionally conservative.

Next steps can include:

- transit routing (TomTom has none)
- better depart-time commentary
- preference-based commute suppression or reminders

For now the goal is to keep the interface stable and the behavior stock-like.
