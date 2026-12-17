# Holiday Architecture

Pegasus exposed holidays as a loop-scoped list synchronized into `/jibo/holidays`.

In BEefy, the holiday path now follows the same broad model:

- system holidays come from a live holiday source
- custom holidays are loop-scoped
- suppressed holidays are represented as disabled records
- the cloud protocol returns the merged list for `PersonListHolidays`

Current behavior:

- `Person/ListHolidays` uses the loop from the request when available
- if no loop is supplied, the cloud falls back to the default loop instead of throwing
- the merged list is built from system holidays (this year and next) plus any custom loop entries; a loop record with the same `EventId` replaces the system holiday

Notes:

- `IsEnabled = false` can be used to suppress a holiday later
- birthdays and other personal events can be added as loop-scoped custom records
- the current system holiday source is `NagerDateHolidayCalendarProvider` (date.nager.at, country from `OpenJibo:Holiday:CountryCode`, default `US`) with a built-in local fallback list for uptime
- nothing in the conversation path writes holiday records today (spoken birthday memory was removed with personal fact memory); custom records come from the cloud state store (`UpsertHoliday`) and loop backups
