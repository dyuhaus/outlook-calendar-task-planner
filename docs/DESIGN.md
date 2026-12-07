# Design

This is a public summary of the app's private specification. Code comments refer to that specification by section number ("SPEC section 7"); the sections that matter for reading the code are summarized here.

## Architecture (SPEC section 3)

Task Planner is one desktop program running under the user's own Windows account. It has no server, service, scheduled task or listening network port. It runs on .NET Framework 4.8, which ships with Windows, so nothing else is installed.

| Component | Responsibility | Network | Writes to disk |
|---|---|---|---|
| Desktop UI (WPF) | Screens, tray icon, tray notifications | None | None |
| Scheduler core | Decides where task blocks go. Pure code, no I/O or clock | None | None |
| Sync coordinator | Reads the calendar, asks for a plan, runs each change through the safety gate, applies it | Through the Graph client only | Log entries |
| Graph client | The seven Graph call shapes below | graph.microsoft.com | None |
| Sign-in | MSAL with the Windows WAM broker; browser fallback with PKCE | login.microsoftonline.com | None (no token cache on disk) |
| Data store | Tasks, settings, daily backups | None | `%LOCALAPPDATA%\TaskPlanner\data` |
| Logger | Daily logs, crash reports, log export | None | `%LOCALAPPDATA%\TaskPlanner\logs` |
| Installer | Per-user install, upgrade, uninstall, built into the exe | None | Install folder and per-user registry keys |

`TaskPlanner.Core` and `TaskPlanner.Infrastructure` target netstandard2.0 and use no Windows APIs, so their tests run on Linux. The Windows-only parts are in `TaskPlanner.App`.

## Microsoft Graph calls (SPEC section 7)

The app makes exactly seven kinds of Graph v1.0 call. Every call sends `Prefer: IdType="ImmutableId"` and `Prefer: outlook.timezone="UTC"`.

| # | Call | Purpose | Fields |
|---|---|---|---|
| 1 | `GET /me/calendar` | Identify the primary calendar | id, name, owner |
| 2 | `GET /me/calendar/calendarView`, every page | Busy time, meeting titles for the screen, the app's own events | id, start, end, showAs, isAllDay, isCancelled, type, subject, the tag. Never body, attendees, location or organizer |
| 3 | `GET /me/calendar/events/{id}` | Re-check one of the app's events right before a change | id, start, end, attendees (only whether there are any), the tag |
| 4 | `POST /me/calendar/events` | Create a work block, lunch, or the write-test event | Fixed template: subject, times, showAs, private, a category, a one-line body, the tag, `transactionId`. No attendees field |
| 5 | `PATCH /me/calendar/events/{id}` | Move, resize or rename one of the app's future events | Only the changed fields |
| 6 | `DELETE /me/calendar/events/{id}` | Remove one of the app's future events | None |
| 7 | `GET /me/calendar/events?$filter=...` on one tag | Look for an existing event with a block's tag right before creating it | id, start, end, isCancelled, the tag; at most 10 results |

Every request URL, including each `@odata.nextLink`, is checked before the token is attached: it must be one of these shapes on `https://graph.microsoft.com/v1.0/me/calendar`, and its `$select` and `$expand` must not name body, attendee, location, organizer or online-meeting fields. The token never goes to another host. A 429 or 503 is retried after `Retry-After` (capped at 60 seconds, 3 attempts in all). Only Graph's error code is logged, never a message or a response body.

### Ownership tag

Each appointment the app creates carries a hidden single-value extended property in the app's own namespace, `String {6f3c2a9e-4b71-4d0e-9a35-1c8e7b52d4a0} Name TaskPlannerBlock`, holding the block ID and a schema version. The tag finds the app's events and stops duplicates. On its own it never grants permission to change an event.

## Safety controls (SPEC section 8)

Every write passes one gate that refuses anything not proven to be the app's own future appointment. Each rule has a test that must pass before a release.

| ID | Rule | Enforcement | Test |
|---|---|---|---|
| C1 | Only the app's own events change | The tag must match a block ID in the local event map **and** the event ID in that map must match | An outside event with the same subject and category gets zero writes |
| C2 | Never involve other people | Creates use a fixed template with no attendees. Before a change or delete the event is re-read; with any attendees it is released, never changed | An app event that gains an attendee is never changed or deleted |
| C3 | Primary calendar only | All paths are `/me/calendar/...` | A write aimed at a secondary calendar fails safely |
| C4 | A failed read is not an empty calendar | A plan is built only from a complete read. A failed page or a failed tag lookup cancels the writes | A failure on page 2 of 3 gives zero writes |
| C5 | No duplicates | Stable block ID in the tag and `transactionId`; a tag lookup (call 7) right before every create, and the gate refuses a create without it | A timeout after a successful create, then a retry, leaves exactly one event |
| C6 | Other meetings stay private | Only times, status and the subject are read. The subject is shown on screen and kept apart from the scheduler's data; it never reaches logs, backups or the log export | Captured request URLs hold no body, attendee, location or organizer field; known subjects never reach a file |
| C7 | History is never rewritten | Events that have started are never moved or deleted | A replan at 2 p.m. leaves every earlier event untouched |
| C8 | Wrong account, no writes | Tenant, user and calendar must match the binding recorded at first sign-in | A different account gives zero writes |
| C9 | Bounded change | At most 50 writes per sync, then pause and alert | A runaway plan stops at the cap |
| C10 | Pause means pause | Paused or Preview: the gate refuses every scheduler write. Only two confirmed user actions may write in Preview: the write test and "Remove future Task Planner events" | Zero scheduler writes in Preview |
| C11 | Stop on permission errors | A 401 or 403 stops all writes until the user signs in again | Revoked consent gives zero further write attempts |

Two guards sit under the gate. The reader refuses any HTTP method other than GET before it leaves the process. The writer sends a request only with a single-use permit that the gate issued for that exact method and event path; anything else is refused and counted on the About screen.

For each release, key controls were broken on purpose (mutation checks) and the build had to fail.

## Scheduling rules (SPEC section 9)

| Area | Rule |
|---|---|
| Working hours | Configurable days, hours and time zone, with daylight saving handled |
| What blocks time | Busy, Tentative and Out of Office, including all-day events. Unknown statuses count as busy |
| Block size | 30 to 90 minutes (configurable). Gaps under 30 minutes stay empty |
| Gaps | 10 minutes between work blocks, 5 minutes around meetings |
| Reserve | At most 80% of a day's free working time is booked |
| Order | Deadline at risk, then priority, then earliest deadline, then oldest. Repeating tasks go first on their own day |
| Dependencies | A task can wait on others; circular chains are rejected |
| Horizon | Starts with 2 weeks and extends a week at a time, up to 12, so every read stays bounded |
| Changes in Outlook | A moved or resized block keeps the new time; a deleted block is not booked again; a block with attendees is released |
| Protection window | Blocks under way or starting within 15 minutes are not moved by routine replanning |
| Sync | Every 5 minutes, and at startup, resume, any edit and "Sync now" |

## Data handling (SPEC section 4)

| Data | Where it lives | Leaves the PC? |
|---|---|---|
| Tasks, settings, the event map | JSON files under `%LOCALAPPDATA%\TaskPlanner\data` | No |
| Daily backups (7 kept) | `...\data\backups` | Only if the user saves a copy elsewhere |
| Logs (14 days) | `...\logs`, with no titles, notes, meeting details or tokens | Only when the user exports them |
| Tokens | Memory only; refresh tokens are held by Windows (WAM) | Access tokens go only to Microsoft Graph |
| Other meetings | Memory only, replaced at each read | Only in a weekly export the user saves by hand |
| The app's appointments | The user's primary calendar, marked Private | Already in Microsoft 365 |

## Installation and deployment (SPEC section 14)

The exe installs itself per user under `%LOCALAPPDATA%\Programs\TaskPlanner`, with a Start menu shortcut, an optional start at sign-in, and an entry in Installed apps. No administrator rights are needed or accepted.

For other people's PCs, `build/make-deploy-tool.sh` builds a deployment tool. Run on the owner's PC, it reads the app registration IDs from the installed app and makes a package with `Install-TaskPlanner.ps1` and `Uninstall-TaskPlanner.ps1`. The package holds no secret, token, account or user data. Its README gives the Intune install, detection and uninstall commands and exit codes. `build/deploy-tool/DEPLOYMENT-TENANT-STEPS.txt` lists what an Entra administrator must allow first.
