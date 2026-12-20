# IDEA-SCOPE — per library: all, none, or only the titles the user picks — **SHAPED, ¬BUILT**

Entry: `agentic/IDEAS.md`, `IDEA-SCOPE`. This file is the shaped version and supersedes it once work
starts. ¬to be implemented before *Pre-implementation checks* pass. Independent of every other open idea.

> Key: `→` leads to / therefore · `∵` because · `¬` not · `!` trap, do not violate · `w/` with.

## The question

Scope today is one tick per library: all of it, or none of it. A user who wants three series out of a
large library has no way to say so → they either process everything or nothing.

Each library gets a three-way scope instead: **All**, **None**, or **Select**, where Select processes
only the series and movies the user chose and ignores the rest. The filter itself is small. What needs
designing is ① how the choice is stored without losing or widening anyone's existing settings, ② what
happens to a title that appears after the choice was made, and ③ what happens to the records of titles
the user just excluded.

## Decided w/ the maintainer, this pass

| # | Decision | Where argued |
|---|---|---|
| `SC-D1` | **Three scopes per library**: All, None, Select | *Storage* |
| `SC-D2` | **Select works on whole titles**: a series or a movie. ¬seasons, ¬single episodes. A ticked series includes every episode it has or later gains | *The scope test* |
| `SC-D3` | **Whether a newly added title joins a Select library automatically is a setting**, ¬a baked-in behaviour | *New titles* |

## ! The governing constraint — a lost choice must fail closed

`LibraryScopeResolver` carries one rule above the others: **an empty allowlist means no items, ¬all
items**. The plugin writes into media folders, so it is opted into. Select adds several new ways for a
choice to go missing: a list that failed to load, a title whose ID changed, a config read by an older
version. → in every one of them the title is **left alone**. A missed sync is visible and one tick from
fixed; a rewritten subtitle in a title the user excluded is the failure this feature exists to prevent.

! `SC-D3`'s automatic mode is the one place this cannot fully hold → *New titles*.

## What the code establishes — read, ¬assumed

### `SC-F1` — one component decides scope, and two callers use it

`LibraryScopeResolver` is consulted by `FullLibrarySyncTask` (`GetItemsInScope`) and
`LibraryEventHandler` (`IsInScope`). Both reach the same private test → a Select rule written there covers
the nightly scan and the event path at once.

! **`POST SyncItem/{id}` does ¬consult it.** It resolves the item and processes it whatever the libraries
say, today, for an unticked library. The config page does not call it. → `SC-R2`.

### `SC-F2` — the disk is asked last, and the title test goes ahead of it

The private test checks the library first and runs `File.Exists(item.Path)` last (AS4). A full scan resolves
scope **twice** (once to build the list, once for `MarkOutOfScope`) → every item that reaches the stat pays
for it twice, over a network share. With one series selected out of a 15,000-item library, a title test placed
after the stat would cost 30,000 of them to find a few dozen files.
→ the title test joins the settings tests, ahead of the stat.

### `SC-F3` — every field the test needs is already on the item

The sweep asks for `Movie` and `Episode` items only. `Episode.SeriesId` names the series without loading it,
and a movie is named by its own `Id` → a Select test is a set lookup per item, ¬a query.

### `SC-F4` — excluded titles are already handled, and one argument must learn about Select

`RecordReconciler.MarkOutOfScope` marks rows for items outside the scope `Stale` after a completed scan.
They leave the panel's counts and keep their vault pointers, and they return when the item is back in scope.
A title the user unticks is the same case as a library the user unticks → **no new mechanism**.

! **An empty scope is ambiguous.** *Nothing is selected* must mark every row; *nothing could be read* must mark
none, or an unmounted share blanks the panel. `MarkOutOfScope` takes `anyLibraryEnabled` to tell them apart
(AS3), and its caller passes whether `EnabledLibraryIds` holds anything. Select breaks that answer both ways:
a Select library is ¬in that array, and one with nothing ticked is enabled yet selects nothing.
→ *Records of excluded titles*.

### `SC-F5` — the config type has two standing traps

Both from `ARCHITECTURE.md`, *Configuration*: collection properties must be **arrays**, ∵ `XmlSerializer`
appends into a `List<T>` initializer on every load; and any deserialization exception makes Jellyfin save
defaults over the user's file. A new nested type must survive both, including a file written before it
existed.

## Design

### Storage — one added property, no migration

`EnabledLibraryIds` keeps its name and meaning: **the libraries set to All**. One array is added:

```csharp
public LibrarySelection[] LibrarySelections { get; set; } = [];

public class LibrarySelection
{
    public Guid LibraryId { get; set; }
    public bool IncludeNewTitles { get; set; }
    public Guid[]? ItemIds { get; set; }
}
```

| Scope | Stored as |
|---|---|
| All | the library is in `EnabledLibraryIds` |
| Select | the library has an entry in `LibrarySelections` |
| None | neither |

- **No migration.** A file from any earlier version has no `LibrarySelections` element → every ticked
  library reads as All and every other as None, which is what they meant.
- ! **A Select library is ¬also listed in `EnabledLibraryIds`.** An older plugin version ignores the element
  it does not know → after a downgrade it reads a Select library as **None**. Listed in both, the downgrade
  would process the whole library.
- **Both present → Select wins**, the narrower reading. `Normalize()` removes the library from
  `EnabledLibraryIds`, drops duplicate entries per library, and replaces a null `LibrarySelections` with an
  empty one, ∵ the API accepts arbitrary JSON.
- ! **A null `ItemIds` is a lost list, ¬an empty one → the entry is dropped and the library reads as None.**
  Turned into an empty list it would mean *process everything* in automatic mode, the exact failure the
  governing constraint forbids. Only an explicit empty list means that. → the property has **no initializer**,
  ∵ one would make a missing list look explicit.
- ¬in `OutcomeStamp` ∵ scope decides *whether* a title is processed, ¬what is written for it. In the stamp,
  ticking one series would re-run the whole library.

### The scope test

In order, cheapest first (`SC-F2`):

1. No path on the item → out.
2. Resolve the library, exactly as `GetLibraryId` does today.
3. The library has a selection → look up the title ID: `SeriesId` for an episode, `Id` for a movie.
   Otherwise the library must be in `EnabledLibraryIds`.
4. Only then `File.Exists`.

- The title test is a **pure static method** (selection + title ID → in or out), so a harness reaches it
  without a media server. `IsUnder` is the precedent.
- Selections are read into a dictionary of hash sets **once per sweep**, beside the virtual folders that are
  already fetched once.
- An episode with no resolvable series matches no entry → out in manual mode.
- A movie that is an alternate version of another is in scope when its primary version is (`SC-P2`).

### New titles (`SC-D3`)

`IncludeNewTitles` decides what `ItemIds` **means**, so that one list is always enough:

| `IncludeNewTitles` | `ItemIds` holds | A title added later |
|---|---|---|
| **off** (proposed default) | the titles to process | ignored until ticked |
| **on** | the titles to **ignore** | processed |

The user sees the same ticks either way. Only what is written on save differs.

- **Why ¬one fixed meaning plus a flag.** With an allowlist, *include new titles* would need a record of which
  titles existed at save time to tell *new* from *unticked*. An ignore-list answers that by construction.
- ! **The two directions fail differently.** With the setting off, an ID that no longer resolves drops a
  title out of scope: safe. With it on, an **ignored** title whose ID changes is indistinguishable from a new
  one and starts being processed. That is inherent to *process whatever I have not excluded*, and it is why
  off is the proposed default. How often IDs change is `SC-P1`. A **whole list** going missing is ¬part of
  that cost: it drops the library to None in both modes → *Storage*.
- ! Switching the setting must rewrite the list from the ticks on screen, ¬reinterpret the stored one.
  Reinterpreted, every chosen title becomes an ignored one.

### Records of excluded titles

- Unticked titles go `Stale` through `MarkOutOfScope` at the end of the next completed scan (`SC-F4`).
  Nothing is deleted or restored: subtitles already synced stay as they are and rollback still covers them.
- Re-ticking brings the rows back on the next full scan, with their outcomes, so nothing is synced again.
- **The empty-scope argument widens** from *is any library enabled* to *can the settings select anything*: no
  library is All and every selection is an empty manual list → a real empty scope, mark everything stale.
  Anything else that found nothing → an unreadable library, mark nothing, as today. In automatic mode an empty
  ignore-list means *everything*, ¬nothing.

### What the user would see

! **A proposal, ¬an approval.** *Ask before adding, removing or restyling anything on the config page.*

- Each row in the *Libraries* list gains an **All / None / Select** choice in place of its tick box.
- Select opens a searchable list of that library's series and movies, with ticks, a count (*12 of 340
  selected*), and the *include new titles automatically* option.
- Titles that were chosen and no longer exist are reported as a count, ¬silently dropped.

Three traps in building it:

- ! **The save path must not read ticks out of the page.** `save()` reads every field from the DOM. A list
  that is filtered by a search, collapsed, or not loaded yet shows only part of the choice → reading it back
  erases the rest. The choice is held in a script variable per library, seeded from the stored config and
  changed only by a tick.
- ! **A list that failed to load is read-only.** Same rule as `configLoaded` on the page today: what could not
  be shown is not overwritten.
- ! **IDs are compared through `normalizeId`.** Two Jellyfin APIs disagree on dashes, and a raw comparison
  renders every title unticked and saves an empty choice.

Titles come from Jellyfin's own item query, restricted to the library and to `Series,Movie`, loaded only when
a library is opened. → no new plugin endpoint, and names are escaped before rendering like every other
server string.

## Cost

Nothing per scan: one set lookup per item, and every title it excludes saves two stats (`SC-F2`). Config size is
≈50–60 bytes of XML per stored title → a 2,000-title choice is ≈120 KB, read once at
load. The page pays one query per opened library.

## Pre-implementation checks — before any code is written

| # | Check | Why it blocks |
|---|---|---|
| `SC-P1` | **When does a title's ID change on Jellyfin 12?** Rename the folder, move it between two paths of one library, remove and re-add the library, replace a movie's file. Record which ones keep the ID | The stored choice is a list of IDs. Decides how prominent the *no longer found* report must be, and how real automatic mode's failure is |
| `SC-P2` | **Merged titles.** A series split over two folders of one library is shown by Jellyfin as one. Does each folder's episode carry the **same** `SeriesId`, and which one does the item query return? Same question for a movie with several versions | If the IDs differ, ticking the visible title covers half of it. The fallback is `SeriesPresentationUniqueKey` and `PrimaryVersionId`, both present in the 12.0.0 package |
| `SC-P3` | **The item query lists every title**, including movies that belong to a collection, which Jellyfin can fold into one entry | A title the list does not show cannot be chosen |
| `SC-P4` | **The config round trip**: an old file with no `LibrarySelections`, a file with entries holding zero, one and many IDs, an entry with **no** `ItemIds` element staying null and distinct from an empty one, saved and reloaded twice, compared element by element | `SC-F5`. A failure here silently wipes every setting the user has |

## Implementation checklist

1. `LibrarySelection`, the property, and its `Normalize()` rules. `configcheck` first (`SC-P4`), including a
   null list dropping its library to None and a library present in both lists.
2. The pure title test, and its call in `IsInScope` ahead of the stat (`SC-F2`).
3. The widened argument to `MarkOutOfScope`, w/ `stalecheck` cases beside the two AS3 added: an excluded title
   keeps its backup row · a re-ticked title counts again.
4. Harness `scopecheck/`, linking the real resolver test: All, None, Select in both modes · an empty list in
   each mode · a null list in each mode, always out · *can the settings select anything* for each of those ·
   a library in both lists · an episode with no series · an alternate movie version · an ID that
   no longer exists. Mutation-prove each case.
5. The config page, **after the ask**.
6. `ARCHITECTURE.md` (*`LibraryScopeResolver`*, *`RecordReconciler`*, *Configuration*), the `README.md` row,
   and the harness index. `verify.ps1` before the commit.

## Open questions for the maintainer

| # | Question |
|---|---|
| `SC-O1` | **The default for *include new titles automatically*.** Off is proposed, matching *opt in, never opt out* |
| `SC-O2` | **Does a library switched from Select to All and back remember its choice?** As designed it does ¬, ∵ only a Select library has an entry. Remembering needs one more stored field |
| `SC-O3` | **What the page looks like**, above |

## Proposed, ¬decided

| # | Proposal | Why it is only a proposal |
|---|---|---|
| `SC-R1` | ~~Narrow the empty-scope guard here rather than as its own fix~~ | **Settled: fixed on its own**, as AS3. This work only widens the argument (`SC-F4`) |
| `SC-R2` | Leave `SyncItem` ignoring scope | It is an explicit request for one item. Its row goes `Stale` at the next scan if the title is out of scope, as already happens for an unticked library |

## Honest limits

- **A choice follows an ID, ¬a name.** If Jellyfin re-creates a title under a new ID, the choice is lost for
  that title, and in automatic mode an ignored title comes back.
- **Excluding a title does not undo anything.** Subtitles already written stay. Rollback is all-or-nothing
  today and this does not change that.
- **The panel lags one scan** after a change, which the invariant permits.

## Rejected alternatives

| Option | Why |
|---|---|
| Replace `EnabledLibraryIds` with one list of libraries and modes | Needs a migration, and a downgrade reads no libraries at all. Adding beside it needs neither |
| List a Select library in `EnabledLibraryIds` too | A downgrade would process the whole library |
| Query Jellyfin per selected title instead of filtering the sweep | Two ways of deciding which library an item is in. The path rule stays the only one |
| Store titles by name or path | Neither is unique or stable, and a path in the config describes the user's library |
| Use Jellyfin tags or a collection to mark titles | Puts the plugin's settings in the user's metadata, where other tools edit them |
| Season or episode ticks | `SC-D2`. Multiplies the list for a need nobody has stated |
