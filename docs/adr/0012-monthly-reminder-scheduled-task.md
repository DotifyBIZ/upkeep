# ADR-0012: The monthly reminder is a scheduled task the person switches on

- **Date:** 2026-12-06
- **Status:** Accepted
- **Deciders:** Product Manager
- **Affected systems:** Settings; `Program.Main` (`--reminder`, `--remove-reminder`); installer (uninstall)

## Context

Upkeep only helps when it is opened. People forget, and Home's "last cleanup" check only speaks to someone already looking at it. A monthly nudge was asked for, without Upkeep running in the background all month.

## Decision

A **Windows scheduled task, off by default**, switched on and off in Settings. It runs `Upkeep.App.exe --reminder` on the 20th of each month at 10:00, or at the next sign-in if the PC was off (`StartWhenAvailable`), as the person themselves with no elevation.

`--reminder` reads the session journal and shows **one Windows notification** only when no session completed in the current calendar month. Otherwise it exits without a word. It never cleans, scans or changes anything.

- The task is registered with `schtasks /Create /XML`, and queried and removed by exit code only. Nothing parses `schtasks` output, which is localized.
- The switch shows whether the task exists in Windows, not a saved setting, so deleting it in Task Scheduler turns the switch off.
- The notification is Windows' own toast API (`ToastNotificationManager`) under an app id registered in the user's hive (`HKCU\Software\Classes\AppUserModelId\Dotify.Upkeep`), which needs no package identity. The Windows App SDK's `AppNotificationManager` was tried first and fails to register in a self-contained unpackaged app. Without a COM activator, clicking the notification dismisses it rather than opening Upkeep; it says to open Upkeep instead.
- The uninstaller runs `Upkeep.App.exe --remove-reminder` before removing files: it deletes the task and the app id registration.
- The 20th rather than the 1st: a reminder on the first day of a month would always fire, since nothing has happened that month yet. By the 20th, someone who already ran Upkeep that month is left alone.

## Options Considered

### A background process or tray icon

- Pros: could remind at any moment.
- Cons: runs all month for one notification a month, and is one more thing a maintenance app would itself want to clean up.

### Remind on the next app start

- Pros: no task at all.
- Cons: reminds only people already opening Upkeep, which is the problem it was meant to solve.

### Scheduled task, off by default (chosen)

- Pros: Windows' own scheduler, nothing resident, gone the moment the switch is off.
- Cons: a task in Task Scheduler that a careful person may notice; Settings names it so they can match it.

## Consequences

- Scheduling the task is Upkeep's own setting, like the update check, not a change to the machine's maintenance state, so it is not journaled. The switch undoes it.
- Months, never days: the check is "this calendar month", matching Milestones.

## References

- ADR-0002 (per-user install, which is why no elevation is needed)
- ADR-0006 (nothing runs without a preview; the reminder runs nothing)
