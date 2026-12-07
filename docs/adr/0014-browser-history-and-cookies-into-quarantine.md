# ADR-0014: Browser history and cookies, cleared into quarantine

- **Date:** 2026-12-07
- **Status:** Accepted
- **Deciders:** Product Manager
- **Affected systems:** Privacy section (`BrowserDataCleaner`, `BrowserDataViewModel`); amends ADR-0008 and ADR-0013 in part

## Context

ADR-0008 deferred clearing browser history and cookies. Unlike caches, they are data a person can be attached to, and clearing cookies signs them out of everything. ADR-0008 said a privacy cleaner, if picked up, must start from per-browser, per-profile, per-data-type selection with its own preview. ADR-0013 then shipped recent lists only. The Product Manager has now chosen: **Chromium browsers and Firefox, history and cookies only**. Form data, open tabs and sessions stay out.

## Decision

A **Browser data** card on the Privacy page lists every profile of Microsoft Edge, Google Chrome, Brave and Mozilla Firefox that holds history or cookies, with the size of each. Each profile has its own History and Cookies tickbox. **Nothing starts ticked.** The Cookies column header says it signs you out, and so does the confirmation whenever cookies are included.

- **Into quarantine, never deleted.** The files are moved through `JournaledRemoval.QuarantineFileAsync`, one `Privacy` session per clear, so History can put them back.
- **Fixed names, derived paths.** Chromium: `History`, `Visited Links` and `Top Sites` for history; `Network\Cookies` and the older `Cookies` for cookies. Firefox: `places.sqlite` for history, `cookies.sqlite` for cookies. SQLite journals and WAL files are never moved: one restored beside a database the browser has since recreated would be replayed into the wrong file. A non-empty one means the browser closed mid-write, so that selection is skipped until the browser has opened and closed cleanly. Profiles are found the way the browsers find them: a Chromium profile is a folder with a `Preferences` file, and a Firefox profile is one with `prefs.js`. The caller names a browser, a profile folder and a kind, never a path. `ClearAsync` re-derives everything and acts only on selections a fresh scan finds.
- **Never touched:** `Bookmarks`, `Login Data` (passwords), `Web Data` (form data and cards), sessions, extensions.
- **Firefox history only where a bookmark backup exists.** Firefox keeps bookmarks in `places.sqlite` alongside history and rebuilds them from its own `bookmarkbackups` when the file is missing. Where that folder is empty, history is not offered for the profile.
- **A running browser is skipped.** It holds these files open. Its row says to close the browser, its tickboxes are hidden, and `ClearAsync` checks again and skips the profile.

## Options Considered

### Clear through the browsers' own UI or command line

- Pros: exactly the browser's semantics.
- Cons: there is no supported, scriptable way to do this for every browser and profile. Automating the UI is fragile.

### Delete rows from the SQLite databases

- Pros: could clear history and keep bookmarks in Firefox; finer-grained.
- Cons: needs a SQLite dependency, writes into a schema the browser owns and changes without notice, and an undo would be a second database write. Moving whole files is reversible by design.

### Delete outright

- Cons: breaks ADR-0006. History and cookies are the person's data, not a cache Upkeep can regenerate.

## Consequences

- **Reverting after the browser has been opened** puts the files back beside the new ones (`QuarantineStore` never overwrites), not in their place. The data is safe, but the browser keeps using its new files. Revert before opening the browser again to get the old history back in place; the message after clearing says so.
- Edge often keeps running in the background ("startup boost"), so Edge profiles may say to close the browser even with no window open.
- A new Chromium browser is one line in `BrowserDataCleaner.Browsers` if it keeps the standard `User Data` layout.

## References

- ADR-0006 (safety model), ADR-0008 (what was deferred and why), ADR-0013 (recent lists)
