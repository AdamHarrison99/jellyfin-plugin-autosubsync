# IDEA-PEAK — check one random episode of a season and assume the rest are in sync — **SHAPED, ¬BUILT**

Entry: `agentic/IDEAS.md`, `IDEA-PEAK`. This file is the shaped version and supersedes it once work
starts. ¬to be implemented before *Pre-implementation checks* pass, `PK-P1` above all. Independent of
`IDEA-SCOPE`; where both exist, Peak works inside whatever scope leaves.

> Key: `→` leads to / therefore · `∵` because · `¬` not · `!` trap, do not violate · `w/` with.
> **Peek** = the one check Peak makes on a season. **Assumed** = skipped on the strength of that check.

## The question

A full scan checks every episode against its own audio. Most seasons come from one release, whose
subtitles tend to be right together or wrong together → on a season that is already in sync, every check
after the first mostly repeats the first answer.

With Peak enabled, the scan checks **one random episode of a season**. In sync → the other episodes are
assumed in sync and skipped. Anything else → the season is processed exactly as it is today.

Skipping is easy. The question is what one good episode is actually evidence **of**, and how the plugin
shows an episode it never measured without claiming that it did.

## Decided w/ the maintainer, this pass

| # | Decision | Where argued |
|---|---|---|
| `PK-D1` | **An opt-in setting.** With it off, nothing changes | *Settings and state* |
| `PK-D2` | **One random episode is checked per season**, and an in-sync result clears **that season only**, ¬the series | *What one episode proves* |
| `PK-D3` | ! **Peak applies to a season only when no episode in it needs other work.** One episode needing a download, an OCR or a duplicate removed → the **whole season** is processed normally | *When Peak does not apply* |

## ! The governing constraint — an assumption may skip work, never write

The plugin's first invariant is that every subtitle is judged against the video's **own** audio. An assumed
episode has not been. That is tolerable for one reason: assuming **leaves the file exactly as it was**.

Two consequences, both load-bearing:

- ! **An assumption never authorises a write, a rename or a delete.** Anything that changes a file still needs
  that episode's own measurement. This is also why deduplication counts as work (`PK-D3`): it deletes on the
  premise that every copy was synced.
- ! **An assumption is never recorded as a measurement.** ¬`Synced`, ¬`Skipped: already aligned`, no
  `AlignedAtMs`. The panel says what was measured, and this was not → *What an assumed episode looks like*.

## What one episode proves

Let a season of *n* episodes hold *k* badly timed ones. The peek clears the season whenever it happens to
draw a good one, with probability (*n* − *k*) / *n*:

| 22-episode season | Wrongly cleared |
|---|---|
| all 22 off | 0% |
| 11 off | 50% |
| 3 off | **86%** |
| 1 off | **95%** |

→ Peak is reliable on seasons that are **all right or all wrong**, and close to blind to a few bad episodes.
! **More peeks do ¬rescue it**: with 3 bad of 22, two draws still clear the season 74% of the time and three
63%. → whether the feature is sound depends on how often real seasons are mixed. That is **unmeasured**, and
it is `PK-P1`.

The same arithmetic is the case for `PK-D2`. Separate seasons are often separate releases → one draw across a
whole series is a draw from a population that is far more likely to be mixed.

## What the code establishes — read, ¬assumed

### `PK-F1` — the saving is on the first pass, ¬on every scan

A subtitle that was checked and has not changed is skipped by `IsStillCurrent` for a partial video hash and a
subtitle hash, with no audio read. → on a library that has been scanned once, Peak saves almost nothing.
It pays in three places: the **first scan**, a newly added **season**, and any change that reopens everything
(a `CheckRevision` bump, or a setting in `OutcomeStamp`).

### `PK-F2` — *in sync* already has an exact meaning

The pre-sync check leaves a file alone by recording `Skipped` with `AlignedAtMs` set. That is the only
outcome that says *the audio agreed with this file as it was found*. The others do not qualify:

| Peek ended as | Clears the season? |
|---|---|
| `Skipped` w/ `AlignedAtMs` | **yes** |
| `Synced` | no: the file was wrong and had to be fixed, so the others probably are too |
| `Skipped` w/ `SkippedMovementMs` | no: the engine judged its own work, which is `Z3` |
| refused, inconclusive, failed, unsupported | no: nothing was confirmed |

→ the peek needs no new measurement. It is one ordinary `ProcessAsync` run, and the rule reads its record.

### `PK-F3` — an episode is several subtitles, ¬one

Work is per track. An English sidecar in sync says nothing about a Spanish one from another source, or
about an embedded track. → a peek clears **tracks of the same kind**, ¬whole episodes → *What a peek clears*.

### `PK-F4` — *other work* is visible before any audio is read

Discovery already offers every job as a target: a missing language is an `Acquired` target and an image track
carries `RequiresOcr`. Two external files in one language slot, w/ duplicate removal on, is the third.
→ `PK-D3` is decided from discovery's answer alone.

! **Hearing-impaired removal does ¬count as pending work.** An external or embedded text track that is already
in sync returns before the Transform stage, so the plugin does not strip it **today**. Peak takes nothing away.

### `PK-F5` — the sweep has no notion of a season

`FullLibrarySyncTask` runs items in parallel in no guaranteed order. Two episodes of a season are normally in
flight together → a peek cannot be bolted onto the loop; it has to finish before its season starts.

### `PK-F6` — the existing *set aside* status fits, and has a rule attached

`SyncStatus.SetAside` means *a setting declined to process this track*, which is exactly this. Such a row
is in no card, is counted in the total, and shows as skipped on its stage row. `SubtitleDeduplicator` already
passes over a target marked that way. ! `ARCHITECTURE.md` requires an **explicit decision** before anything
else joins that status → `PK-O2`.

### `PK-F7` — dry run measures nothing

Dry run returns before the pipeline → there is no peek result to act on. In dry run Peak does nothing and the
report stays *would be synced* for every episode. ! It must ¬report a saving it cannot know.

## Design

### The season plan

A new pure class, `SeasonPeak`, takes one season's episodes, their discovered targets and their stored rows,
and answers: which episode to check, and afterwards, which episodes are assumed. No I/O → a harness reaches
all of it.

**A season is eligible when all of these hold:**

- it resolves to a real season, and is ¬the specials season (`PK-R1`);
- ! **no episode in it has other work to do** (`PK-D3`);
- it has at least **3** episodes (`PK-R2`);
- ! **no episode in it has ever come out `Synced` or `Failed`**, whatever settings that was under. Such a row
  is direct evidence of a season that is not uniform, and outranks any peek;
- it has not been opened before, i.e. it holds no current measured or assumed row → *Later scans*. ! **One
  exception: a season whose assumptions have ended is open to a new peek, whatever measured rows it holds.**
  An episode added later, or one holding a kind of track the peek did not clear, leaves such a row, so without
  this a lost peek could often never be replaced. Every other rule above still applies.

### The sweep runs in two passes

1. **Pass one**: one peek per eligible season, plus everything Peak has no interest in (movies and
   ineligible seasons), in parallel as today.
2. **Pass two**: the remaining episodes. A cleared season's are recorded as assumed; the rest are processed
   normally.

- The peek is drawn at random from the season's episodes. ! An episode held by
  `MediaReadiness` or `MediaTailProbe` yields no outcome → draw another, ∵ a file still arriving is ¬evidence
  against a season.
- Reconcile, gate commit and progress stay per item in both passes. Progress counts items over the same
  total, so the bar does not restart.
- Cancelled between the passes → nothing was assumed. The next scan finds the peek's own row in a season that
  now counts as opened, and checks the rest individually: slower, ¬wrong.

### What a peek clears

A peek clears **kinds of track**: origin (external or embedded) + language + forced + hearing-impaired, and how
many of that kind the episode had. Another episode is assumed only if **every** runnable track on it is of a
cleared kind, in no greater number.

- One kind not cleared → the **whole episode** is processed normally. Half-assumed episodes are never made.
- ! A track with no language clears nothing and is never assumed, as with `SuppressOcrCoveredByText`: two
  unlabelled tracks need not be the same language.
- Tracks discovery already marked unsupported or set aside are left out of the test and recorded as today.

### When Peak does not apply (`PK-D3`)

A season is processed in full, as though Peak were off, when discovery offers **any** of its episodes a missing
language to download · an image track to convert · two or more external files of one kind while duplicate
removal is on.

- → every episode of the season must be discovered before its peek is drawn. Discovery reads no audio
  (`PK-F4`).
- It costs each episode's check once; afterwards they are skipped as unchanged like any other.
- ! **Work that can never be finished keeps Peak off for that season.** A language no provider has stays a gap,
  so discovery goes on offering it. Accepted w/ the decision: the result is today's behaviour, ¬a wrong one.

### What an assumed episode looks like

- **Record**: `SetAside`, stage `Verify` skipped, message *another episode of this season was checked and is in
  sync*, and a new field `AssumedFromId` naming the peek's record. No `AlignedAtMs`, no `OutputPath`.
- **Fingerprint captured** as for any other row. This is what lets a later replacement be noticed. ! **The first
  one costs more than a repeat scan**: besides the head-and-tail hash and the subtitle hash, `CaptureFingerprint`
  reads `InteriorProbe`'s 24 samples of 64 KB, ≈1.5 MB in 24 seeks. Repeat scans compare the partial hash alone.
- ! A row holding a `BackupPath`, or one the plugin `Created`, is **never** overwritten with an assumption. It is
  rollback's only pointer.
- **Panel**: counted in the total and as skipped on the *Audio check* row. ¬counted as *already in sync*.
- **Log**: one Information line per cleared season: the series, season, which episode was checked, where its
  cues sat, and how many were assumed. W/out it, *why was this episode not checked* cannot be answered from a
  field log.

### Later scans — when an assumption ends

An assumed row holds while its own fingerprint matches, its stamp is current, and the row it was
`AssumedFrom` still exists and is still in sync, and no episode of the season has other work.

| What changed | Result |
|---|---|
| The episode's subtitle or video | that episode is checked itself |
| ! A new episode joins an opened season | **checked itself**, ¬assumed: it was not part of the season the peek was drawn from, and may be another release |
| The checked episode is deleted, or no longer reads in sync | the season's assumptions end, and one new peek is drawn if the season is still eligible; otherwise each episode is checked itself |
| ! Any episode of the season gains other work, a new episode included | the season's assumptions end, and the next full scan checks every episode not yet measured (`PK-D3`) |
| A `CheckRevision` bump or an outcome setting | every row lapses, and each season costs one peek again |
| Peak turned off | every assumed row is checked on the next scan |

- **No re-draw on an unchanged season.** A new random episode every night would check the whole season
  eventually, at a steady nightly cost that erases the point of the feature.
- ! **The two other entry points honour an existing assumption but never create one.** An event for an
  assumed, unchanged episode leaves it alone; without that, a metadata refresh after a server restart would
  check every assumed episode one by one, ∵ `ItemChangeGate` forgets everything on restart. A genuinely new
  episode arriving by event is checked itself. `SyncItem` names one item explicitly and always checks it.
- ! **Peak goes in `GateStamp` and ¬in `OutcomeStamp`.** In the gate, turning it off reopens assumed episodes
  on the event path. In the outcome stamp, toggling it would re-run every subtitle in the library.

## Settings and state

- **One checkbox, off by default.** Its place and wording are an **ask** (`PK-O3`). The description has to say
  that skipped episodes are assumed and ¬checked.
- **Constants, ¬settings**: one peek per season, a minimum of 3 episodes.
- **State**: `AssumedFromId` on `SyncRecord`, nullable so older rows read as *not assumed*. It is a value type →
  `Clone()` needs no change. Whether a season has been opened is read from its rows → no second store.

## Cost

From figures already in `ARCHITECTURE.md`: an audio check is 2–6 s per title.

| A 22-episode season, all in sync, first scan | Audio read |
|---|---|
| Today | 22 checks, ≈44–132 s |
| Peak | 1 check, ≈2–6 s, plus 21 first-time fingerprints: 24 scattered 64 KB reads each, besides the head and tail |

- ! **The fingerprints are ¬free, and their time is unmeasured** (`PK-P2`). Over a network share 24 seeks per
  episode could take back part of the saving.
- **Embedded tracks save more**: each is extracted by ffmpeg from the full video before it can be checked, and
  an assumed one is not. The size of that is unmeasured (`PK-P2`).
- A season that is **¬**cleared saves nothing and costs nothing extra: the peek was one of the checks it needed.
- The second pass waits for the slowest peek of the first. On a large library that is negligible; on a manual
  scan of one season it makes the first check sequential.

## Pre-implementation checks — before any code is written

| # | Check | Why it blocks |
|---|---|---|
| `PK-P1` | ! **How uniform are real seasons?** From a record store of a fully scanned library, read-only: per season and kind of track, how many episodes were found in sync against synced, refused or inconclusive. Then replay Peak over it, every possible draw, and report **how many out-of-sync episodes it would have skipped** against how many checks it saved, and **how many seasons `PK-D3` rules out** | The feature's whole premise. No measurement of it exists. If mixed seasons are common the honest answer is ¬to build it |
| `PK-P2` | **What the first pass actually costs per episode**, external and embedded apart, from field-log timings, **and what a first-time fingerprint costs** on the same storage, w/ `InteriorProbe`'s samples included | The difference is the saving. Says whether the saving is worth a second sweep order |
| `PK-P3` | From the same data: **does a season of one release behave better than a season of several?** Group by release name in the filename | If it separates cleanly, *same release as the checked episode* is a cheap condition that removes most of the risk |
| `PK-P4` | `SeasonId` on real episodes: missing, shared by a series split over two folders, double episodes, specials | Decides what *a season* is in code |

! The record store is the maintainer's library in full: ask for access, and delete the copy once read.
`PK-P1` can use only rows whose first outcome survives. A row since re-synced or re-stamped no longer says how
the file was **found** → report how many rows were usable.

## Implementation checklist — ¬to be started before `PK-P1` is answered

1. `SeasonPeak`, pure: eligibility, other work, kinds, the draw (random source passed in), which episodes are
   assumed, when an assumption ends.
2. `AssumedFromId` on `SyncRecord`, and the orchestrator's exit that records an assumption under the target
   lease. `storecheck` for the older shape.
3. The two-pass sweep in `FullLibrarySyncTask`, and the *honour, never create* rule in `LibraryEventHandler`.
4. The setting, `GateStamp`, `configcheck`, and `gatecheck` in both directions.
5. Harness `peakcheck/`, linking the real class: a cleared season · each outcome that must ¬clear · an uncleared
   language · an extra track of a cleared kind · an unlabelled track · each kind of other work, on one
   episode, ruling the whole season out · a cleared season gaining other work · a past
   `Synced` row ruling the season out · a new episode · a replaced subtitle · a deleted peek, in a season that also
   holds a measured row from an episode added later · a held peek
   drawing again · a row with a backup left untouched. Mutation-prove each case.
6. `dedupecheck` / `stalecheck` cases: an assumed row neither blocks nor joins duplicate removal, and leaves
   when its subtitle does.
7. The config page, **after the ask**. `README.md` row, `ARCHITECTURE.md`, the *set aside* paragraphs in
   `CLAUDE.md` and `ARCHITECTURE.md`, which name the cases allowed there. `verify.ps1` before the commit.

## Open questions for the maintainer

| # | Question |
|---|---|
| `PK-O1` | ~~One episode needing other work: does Peak step aside for that episode, or for the whole season?~~ **Answered: the whole season** → `PK-D3` |
| `PK-O2` | **Are assumed episodes allowed on no card**, showing only as skipped on the *Audio check* row, or should the panel gain a count of its own for them? |
| `PK-O3` | **The label and place of the setting.** *Peak* is the working name; a label that says what it does (*check one episode per season*) would need no explanation |

## Proposed, ¬decided

| # | Proposal | Why it is only a proposal |
|---|---|---|
| `PK-R1` | Never assume a specials season | Specials usually come from many sources. `PK-P1` can confirm or drop it |
| `PK-R2` | At least 3 episodes | At two, the saving is a single check for the same risk |
| `PK-R3` | An inconclusive peek does ¬draw again | Episodes of one series tend to share the mix that defeats the check, so a second draw likely repeats it. Cheap to change if `PK-P1` shows otherwise |

## Honest limits

- **Some out-of-sync episodes will be skipped, and nothing will say which.** This is the trade the setting
  makes, and why it is off by default.
- **The saving is mostly one-time** (`PK-F1`).
- **The peek inherits the audio check's blind spots.** A subtitle that is right on average and wrong in
  sections reads as in sync (`IDEA-SECTIONS`, `SE-F1`) and would clear a season. ! An assumed episode must
  also never serve that feature as a *baseline*: it has no measurement behind it.
- **Seasons with a permanent gap gain nothing** (`PK-D3`). With downloads on, one subtitle no provider has is
  enough. `PK-P1` should count how many seasons that leaves.
- **Hard-to-measure series gain nothing.** Their peeks are inconclusive and every episode is processed.

## Rejected alternatives

| Option | Why |
|---|---|
| Clear the whole series from one episode | `PK-D2`. Seasons are often separate releases |
| Record assumed episodes as *already in sync* | The panel would report a measurement nobody made |
| Write no record for an assumed episode | The episode vanishes from every count, which is how suppressed tracks once went missing (`K3`), and nothing notices its file being replaced |
| Take the first episode instead of a random one | A premiere is the episode most likely to be sourced or fixed separately |
| Copy the checked episode's shift onto the others when it is **out** of sync | A write without that episode's own measurement: the governing constraint |
| Let a past out-of-sync result be outvoted by a good peek | Direct evidence of a mixed season, set aside for a random draw |
