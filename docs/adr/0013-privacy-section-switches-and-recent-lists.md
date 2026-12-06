# ADR-0013: A Privacy section for Windows' sharing switches and recent lists

- **Date:** 2026-12-06
- **Status:** Accepted
- **Deciders:** Product Manager
- **Affected systems:** New Privacy section; Session journal (`SessionKind.Privacy`); amends ADR-0008 in part

## Context

ADR-0008 deferred a privacy cleaner because history, cookies and saved logins are irreversible in a way caches are not. The Product Manager has since chosen a narrow scope: **recent lists and browser cache only**. Browser caches are already in Cleanup. Separately, Windows' own sharing switches (advertising ID and the rest of Settings › Privacy & security › General) were asked for as a review.

## Decision

A **Privacy** section in the navigation, between Cleanup and Files, with two parts.

**What Windows shares.** Five switches, each the per-user value Settings itself writes: advertising ID, tailored experiences, suggested content in Settings, language list for websites, and tracking app launches. All live under HKCU, so no elevation. Each change is a `SystemSettingChangedEntry` in its own `Privacy` session, journaled before the write, and History puts it back. Where Group Policy forces a switch off (`DisabledByGroupPolicy`, `DisableTailoredExperiencesWithDiagnosticData`), the switch is replaced by "Set by your organization" and writing is refused, since the user's value would change nothing.

**Recent lists.** Recent files (the shortcuts in `%AppData%\Microsoft\Windows\Recent`), jump lists (`AutomaticDestinations`, `CustomDestinations`), File Explorer's typed paths and the Run box history. Scanned first and shown with counts; nothing is cleared until the person confirms. Files go to **quarantine**, never deleted outright, and the two registry lists are snapshotted with `RegistryKeyBackupService` before their values are removed. Pinned jump-list items live in the same files as recent ones, so jump lists are not selected by default and the row says pins go with them.

**Came with Windows.** Apps gains a filter for the Store apps Windows installs for everyone, from a fixed list of package names (`PreinstalledApps`), not a guess from install dates. Nothing is pre-selected and uninstalling still goes through the usual confirmation. Settings, Store, Edge, Photos, the small inbox tools and Dev Home (now "Windows Advanced Settings") are never on it. The list is kept by hand.

Still out of scope, as ADR-0008 says: browser history, cookies, saved form data and passwords. The secure shredder stays deferred.

## Options Considered

### A card inside Cleanup

- Pros: no new section.
- Cons: Cleanup is about space; these are about what Windows keeps and shares, and the switches are not a cleanup at all.

### Delete recent lists outright

- Pros: simpler; the lists rebuild themselves.
- Cons: a jump list can hold pins someone set up by hand. Quarantine makes it one click to undo, which matches ADR-0006.

### Own section, everything reversible (chosen)

## Consequences

- Ten navigation sections instead of nine.
- "Track app launches" off also stops Speed check's "last started by you"; the row says so rather than a dialog.
- Explorer may hold a recent-list file open; such a file is skipped and reported, not forced.

## References

- ADR-0006 (preview, quarantine and journal)
- ADR-0008 (the deferral this narrows)
