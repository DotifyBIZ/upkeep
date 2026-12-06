# ADR-0011: Quarantine expiry is offered with a preview, not run automatically

- **Date:** 2026-12-06
- **Status:** Accepted
- **Deciders:** Product Manager
- **Affected systems:** Quarantine (`QuarantineStore`); Settings; amends ADR-0006

## Context

ADR-0006 says quarantined files are kept for 7 days and that "quarantine purge runs at app start". The setting was built and saved, but the purge never was: nothing deleted anything by age, so quarantine only grew, and Settings told people their files "are deleted for good once the retention period passes" when they were not.

Building the purge as written would add the one place in Upkeep where files are deleted for good without the person seeing the list first. Every other irreversible action is previewed.

## Decision

Quarantine expiry is **offered, never automatic**. Settings lists the quarantined sessions held longer than the retention period (named by the session that moved them where the journal still has it, with their size) and a "Delete these permanently" button, with a note that History can no longer put those files back.

The store re-derives what has expired when the button is pressed and deletes only the sessions that are both on the list shown and still past retention (`PurgeExpired`), the same intersection rule the elevated helper follows.

The default retention moves from 7 to **30 days**: a month to change your mind. A saved setting keeps its value; the range stays 1–90 days.

## Options Considered

### Automatic purge at app start (ADR-0006 as written)

- Pros: quarantine never grows past the retention period without anyone acting.
- Cons: deletes the person's own files for good without a preview. A stale or wrong clock would delete early, with nothing on screen to say so.

### Offered with a preview (chosen)

- Pros: nothing is deleted for good without the person seeing what it is; matches "nothing happens without a preview".
- Cons: quarantine keeps growing for someone who never opens Settings. The Home check for disk space still flags a full drive, and "Empty now" is still there.

## Consequences

- Retention is now a promise about when files are *offered*, not when they disappear. The user guide, admin guide and README say so.
- Reverting a session whose quarantine was deleted reports those files as not restored, as ADR-0006 already allows.
- The machine-scope quarantine under `%ProgramData%` (helper-side) is not covered yet; it needs its own helper operation and gets one when there is a reason to build it.

## References

- ADR-0006 (the safety model this amends)
- ADR-0005 (the intersection rule `PurgeExpired` follows)
