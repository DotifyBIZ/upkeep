# ADR-0015: A file shredder that is honest about SSDs

- **Date:** 2026-12-07
- **Status:** Accepted
- **Deciders:** Product Manager
- **Affected systems:** Files section (`FileShredder`, `DriveKind`, `ShredderViewModel`); amends ADR-0008

## Context

ADR-0008 deferred a secure shredder because overwriting a file cannot guarantee it is gone from an SSD. Wear levelling and TRIM mean the drive may keep older copies of the blocks somewhere the file system can no longer reach. Most Windows 11 PCs have SSDs. The Product Manager chose to ship one anyway, on one condition: it must say plainly when it can't promise.

## Decision

**Files › Shredder.** The person picks files one by one with Windows' file picker; folders are not accepted. Each file is overwritten once with random bytes, flushed to the disk (`WriteThrough` and `Flush(true)`), renamed to a random name and deleted. One pass is enough on modern drives; more passes add time and no safety.

- **Preview first.** Every file is listed with its size or, if refused, why. The preview always says it can't be undone.
- **The SSD caveat.** `DriveKind` asks the storage driver whether the drive has a seek penalty, which is the property Windows' own Optimize Drives uses to tell an HDD from an SSD. It needs no administrator rights. Unless every drive involved is known to be a spinning disk, the preview says copies can survive and that drive encryption (BitLocker) is what protects them. A network share or a drive Windows can't classify counts as "can't promise".
- **Cloud copies.** A file under a OneDrive folder is shredded locally, and the preview says the cloud copy stays. Online-only placeholders are refused, since opening one would download it first.
- **Refused:** folders, missing files, links and junctions (overwriting one writes through to something else), and anything under Windows, Program Files or Upkeep's own data. Paths are normalised before the check, so `..` can't walk out of it.
- **Journaled, not reversible.** Each file is recorded as a `FileDeletedEntry` in a `Files` session before it is touched, so History shows what was shredded and that it can't come back.
- `ShredAsync` re-checks the plan's paths and acts only on those that still pass.

## Options Considered

### Leave it deferred, and point to BitLocker instead

- Pros: no promise to qualify.
- Cons: the person asked for a shredder. On HDDs, and for casual recovery tools on any drive, overwriting does help.

### Multiple passes (DoD 5220.22-M, Gutmann)

- Cons: written for older magnetic media. Extra passes add time and wear, and do nothing more on an SSD.

### Use `cipher /w` on the free space afterwards

- Cons: wipes a whole volume's free space, which takes minutes to hours and is unrelated to the files picked. Out of proportion to a preview the person reads in seconds.

## Consequences

- The SSD note will show on most machines. That is the honest outcome, not noise.
- Encryption status is not read. `Win32_EncryptableVolume` needs administrator rights, so the note recommends BitLocker without claiming whether it is on.
- Drag and drop onto the tab is not in this version. Picking files is enough to start with.

## References

- ADR-0006 (safety model), ADR-0008 (why it was deferred)
