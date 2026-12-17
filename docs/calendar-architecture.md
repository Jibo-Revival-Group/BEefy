# Calendar Architecture

Pegasus treated calendar as a loop-scoped report surface, with report output fed by the
household context instead of an isolated generic calendar service.

In BEefy, the current calendar path follows the same broad shape:

- calendar report output is loop-scoped
- the report provider reads a member's iCal feed (saved in BEacon) when one is configured, otherwise persisted loop calendar events
- birthday and other personal dates already live in the loop-scoped holiday list
- the personal report merges the report provider output into the spoken flow

Current behavior:

- `IcalCalendarReportProvider` reads the robot's saved iCal feeds: the voice-identified speaker's own feed, else the feed saved with the report's name, else the only feed; a name that matches no feed never reads someone else's. Fetches are cached for 1 minute (45 seconds after a failure), and a failed fetch or parse reports a calendar service error
- with no usable feed it falls back to `CloudStateCalendarReportProvider`, which lists today's and tomorrow's loop calendar events together with the merged holiday list
- birthdays and custom holiday entries can therefore appear in the calendar section
- the personal report still degrades safely when no calendar data is available

Notes:

- both providers are in-process behind `ICalendarReportProvider`
- commute is documented separately in [commute-architecture.md](commute-architecture.md)
