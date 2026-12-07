# Outlook Calendar Task Planner

A Windows desktop app that books time for your tasks in your Outlook calendar. You enter tasks with an estimate, a priority and a deadline. The app finds free time around your meetings, books work blocks as private appointments, and keeps the plan up to date as your calendar changes. It never touches an event it did not create.

## About this repository

I built this app in November and December 2026 for my own use at work, and I use it there every day. This is an anonymized copy of the source (version 1.1.1, plus the deployment and uninstall scripts) for my portfolio.

- The employer's name, tenant, app registration, people and business configuration are not in this copy. The app never had them in source: the tenant ID and client ID are typed in on the first-run screen.
- The test and release records, the internal specification and the development history are not included. This copy starts with one new commit.
- All test data is synthetic: fake GUIDs such as `11111111-2222-3333-4444-555555555555` and `example.org` addresses.
- It is published for portfolio review only. No license is granted. See [NOTICE.md](NOTICE.md).

## Why it exists

Outlook shows when you are busy, but not when your own work gets done. Blocking time by hand goes stale as soon as a meeting moves. This app keeps a task list on the PC and turns it into calendar time, so colleagues see real availability and the owner sees a realistic day.

The hard part is trust. A tool that writes to a work calendar must never move someone else's meeting, invite anyone, or lose track of what it booked. So most of the design is about safety rules that the code enforces and the tests prove.

## How it works

```mermaid
flowchart LR
    U[You] -->|tasks, estimates,<br/>deadlines| APP[Task Planner<br/>WPF desktop app]
    APP -->|sign-in through Windows<br/>WAM broker, MSAL| ENTRA[Entra ID]
    APP -->|1. read the calendar,<br/>every page| GRAPH[Microsoft Graph<br/>/me/calendar]
    APP -->|2. plan around meetings<br/>pure scheduler code| APP
    APP -->|3. each write passes<br/>the safety gate| GATE{Safety gate<br/>C1 to C11}
    GATE -->|create, move or delete<br/>its own future events only| GRAPH
    APP <--> DATA[(Local JSON files<br/>tasks, settings, backups, logs)]
```

1. Every 5 minutes, and after any edit, the app reads the planning window of the primary calendar through Microsoft Graph. It follows every page. A failed page cancels the whole cycle.
2. The scheduler places each task as early as possible inside working hours. Blocks are 30 to 90 minutes, with buffers around meetings, and a fifth of each day stays free. The scheduler is plain deterministic code: the same inputs always give the same plan. No AI runs inside the app.
3. Each change is checked by one safety gate. It refuses anything that is not provably the app's own future appointment. A write leaves the process only with a single-use permit that the gate issued for that exact request.
4. If you move, resize or delete a booked block in Outlook, the app keeps your change and plans around it.

## Safety rules

Each rule has automated tests, and for each release the key rules were broken on purpose to prove that the tests catch it.

| Rule | What it guarantees |
|---|---|
| C1 | Only the app's own events can change: a hidden ownership tag **and** the event ID in the local map must match. A matching subject or time never counts. |
| C2 | No other people: no attendees are ever sent. An event that gains attendees is released, never changed. |
| C3 | Primary calendar only, through `/me/calendar/...` paths. |
| C4 | A failed or partial read is not an empty calendar: nothing is written that cycle. |
| C5 | No duplicates: a stable block ID in the tag and the `transactionId`, and a tag lookup right before every create. |
| C6 | Other meetings stay private: only times, status and the title (for the screen) are requested. Body, attendees, location and organizer are never requested. Titles never reach logs, backups or files. |
| C7 | History is never rewritten: an event that has started is never moved or deleted. |
| C8 | Wrong tenant, user or calendar means no writes. |
| C9 | At most 50 writes per sync; above that it pauses and alerts. |
| C10 | Pause and Preview (dry run) block every scheduler write. |
| C11 | A 401 or 403 stops all writes until you sign in again. |

More detail: [docs/DESIGN.md](docs/DESIGN.md).

## Features

- Tasks with estimates, priorities, deadlines, dependencies and repeating schedules (daily, weekly, monthly by date or pattern).
- Today, Tasks, Week and Settings screens, a system-tray icon, and five themes (Match Windows, Light, Dark, Midnight, Warm) with text contrast of 5.9:1 or better.
- Lunch booking, a morning Done/Not done review, and an "at risk" badge for deadlines that cannot be met.
- A weekly export to CSV for timesheets: task time per task, plus the week's other meetings.
- Preview mode, which plans but writes nothing, and a guided write test (create, move, delete one throwaway event) that must pass before booking can be switched on.
- Daily backups with restore, and log files that never hold task titles, meeting details or tokens.
- A per-user installer built into the exe: no administrator rights, no installer framework.
- A deployment tool for IT: it makes an install package with the app registration IDs filled in, with Intune-ready install, detection and uninstall commands.
- An automated self-test (`--self-test`) that runs the acceptance checks against the real mailbox, with no manual steps.

## Tech stack

| Area | Tools |
|---|---|
| App | C#, .NET Framework 4.8, WPF, WinForms `NotifyIcon` for the tray. x64 only; nothing to install on the PC. |
| Sign-in | MSAL 4.92 with the Windows WAM broker, falling back to the system browser with PKCE. Delegated `Calendars.ReadWrite` only. |
| Calendar | Microsoft Graph v1.0 through `HttpClient`: seven call shapes, no Graph SDK. |
| Storage | JSON files under `%LOCALAPPDATA%\TaskPlanner\`. No database. |
| Tests | MSTest on .NET 10, run on Linux against a simulated Graph. |
| Release | `build/release.sh`: tests, vulnerability check, exe check, SHA-256 hashes and an SPDX SBOM. |
| Deployment | PowerShell install and uninstall scripts, packaged for Intune (Win32 app, user context). |

Only Microsoft packages are used: MSAL, MSAL Broker and System.Text.Json at run time; MSTest and the .NET Framework reference assemblies to build and test.

## Repository layout

```text
src/TaskPlanner.Core/            scheduler, recurrence, safety gate, account binding, Graph URL rules, log redactor (no I/O)
src/TaskPlanner.Infrastructure/  Graph client, JSON store, logs, log export, themes, sync cycle (no Windows APIs)
src/TaskPlanner.App/             WPF screens, tray, MSAL sign-in, built-in installer, self-test
tests/TaskPlanner.Core.Tests/    tests for Core and Infrastructure, against a simulated Graph
build/                           release script, work-PC test kit, deployment tool and install package templates
tools/                           release check of the built exe, icon generator
design/themes.json               theme colors with their measured text contrast
docs/DESIGN.md                   architecture, Graph calls, data handling and safety rules
```

## Run the tests

Requirements: the .NET SDK version pinned in `global.json` (10.0.404). The tests run on Linux, macOS or Windows. Nothing below signs in to Microsoft 365.

```bash
dotnet test tests/TaskPlanner.Core.Tests
dotnet build src/TaskPlanner.App -c Release   # cross-compiles the WPF app; on Linux too
```

`build/release.sh`, `build/make-test-kit.sh` and `build/make-deploy-tool.sh` also read release records that are not part of this copy, so they do not run here unchanged.

## My role

I set the requirements and wrote the specification, made the design and safety decisions, and ran every acceptance test on my work PC before each release. The code was written by Claude (Anthropic), an AI model, working from my specification and under my review; the app's About screen says so too. Releases went through gates: read-only first, then a dry run, then live writes starting with one throwaway test event.

Author: David Yuhaus ([dyuhaus.com](https://dyuhaus.com))
