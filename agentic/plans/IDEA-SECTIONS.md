# IDEA-SECTIONS — find the cuts inside an episode and mend them, only where two methods agree — **SHAPED, ¬BUILT**

Entry: `agentic/IDEAS.md`, `IDEA-SECTIONS`. This file is the shaped version and supersedes it once work
starts. ¬to be implemented before *Pre-implementation checks* pass, and ¬before `IDEA-ASR` is built —
this feature has no speech source of its own (`SE-D2`).

> Key: `→` leads to / therefore · `∵` because · `¬` not · `!` trap, do not violate · `w/` with.

## The question

The audio check fits **one** global shift to a sample of the episode, then compares the first half of
the windows against the second (`SyncVerifier`, *The drift test*). Both questions are blind to a
subtitle that is right on average and wrong **in sections**: a release whose cut or edit differs from
the one the subtitle was timed to leaves a block 0.2–0.5 s off while the rest sits on the speech. The
global fit lands on the majority, the halves agree w/ each other, and the verdict is `Aligned` → the
plugin skips the file, correctly by its own definition.

`alass` is the one engine that models such steps and it cannot be used: at its default split penalty it
ignored 0.3–0.4 s steps and applied a single global shift, and at low penalties (2, 0.5) it scattered
lines by tens of seconds. ∵ the plugin dispatches to `ffsubsync` alone (*Why there is one engine*),
this was never an option on the shipping path either.

An offline prototype shows the steps are **measurable** with speech recognition and **mendable** by
shifting each section by its own offset. The question is ¬whether that works on a good day — it did on
one of three trial episodes — but **when the plugin may trust it enough to write**, given that the
file it would change is one the audio check already calls correct.

## Decided w/ the maintainer, this pass

| # | Decision | Where argued |
|---|---|---|
| `SE-D1` | ! **A mend is kept only when BOTH independent methods support it.** ① the speech per-line re-measure comes back as one section, **and** ② the audio check (onset/VAD, a different signal) on the mended file confirms it is better: still `Aligned`, drift between halves not larger, strength not lower. **Either disagrees → the mend is thrown away, never placed**, and the plugin discards the episode's subtitle and goes to download replacements through the `IDEA-ACQUIRE` loop, each candidate verified against the audio before it is kept | *The both-methods rule*, `SE-F7` |
| `SE-D2` | **No second ASR route.** Builds on `IDEA-ASR`'s pinned whisper payload (`AS-D3`) and its **oracle-is-a-fallback, ¬a-default** decision (`AS-D2`). ¬delegation, ¬a configurable endpoint | *Where it runs*, *Cost* |
| `SE-D3` | **A fallback, ¬a default.** Reached only on doubt, in tiers of rising cost; **off by default**; a library-wide run is ¬acceptable | *The trigger*, *Cost* |
| `SE-D4` | **Block-aware segmentation**: best single cut **or** best two-cut block (a section that returns), recursive. A one-jump-per-episode first version looked plausible and **over-corrected** | `SE-F5` |
| `SE-D5` | **Every split is a claim that must beat chance**: ≥20 matched lines each side, adjacent section medians ≥ `SectionStepMs` apart, and a win over the best split of every one of 199 shuffled copies | *Change-point detection* |
| `SE-D6` | ! **Never check the same subtitle twice.** Providers repeat one file under several names (in the prototype's real run, candidate 1 had the same cues, text **and** times, as the live subtitle, and candidates 2 and 3 matched each other). Before a candidate is judged, its **cue text and times** are compared with the live subtitle and with **every candidate already checked** this run; a duplicate is skipped and costs no verification. **Amended by `SE-F14`:** the same text with every time moved by **one constant** is the same subtitle too (the verifier already tries a constant shift); the same text at another **rate** is ¬ | *Replacement: never the same file twice* |

## ! The governing constraint — the re-measure cannot prove the shift sizes

Of everything `SE-D1` asks for, ① is the weaker half and the plan must say so rather than let it read
as verification.

The speech re-measure transcribes **the same audio** and matches it to the mended cues. Whisper hears the
same words at the same times on a re-run, so shifting a section by its own median offset makes that
section's offsets flat **by construction** — whether the median was a good estimate or a poor one. This is
`Z3` again (a measurement agreeing with the computation that produced its input), arriving from a fourth
direction after `IDEA-VAD` and `IDEA-ASR`.

→ ① proves **two things only**: the edit applied cleanly (no cue lost, no cue mis-assigned to a section), and
**no step remains** at the segmentation's resolution. It does **¬** prove any shift is the right size.
→ ② is therefore the only half that can say a shift moved the file *toward* the audio rather than merely
*flat* — and it is the half with the least resolution, because the episodes selected for this check are
selected for **weak** audio evidence (`SE-F8`). That tension is the design's central cost, stated again in
*Honest limits*.

! **A consequence for cost:** the re-measure needs **no new transcription** — the transcript does ¬depend
on the subtitle. It is a recomputation over the cached per-minute transcript against the mended cues.

## What the prototype established — measured, ¬assumed

All of it on an offline prototype (Python, run against one season of an older series), ¬on the plugin and
¬on the pinned payload. Nothing below is a measurement of shipping code.

### `SE-F1` — the shipping check cannot see these files

The check's evidence is one fit over ≈7 one-minute-scale windows plus a halves comparison. A block that is
off by 0.2–0.5 s sits inside the centred bound (`AlignedWithinMs=200` around `TypicalLeadMs=170`) or just
past it for the windows it touches, and a block covers only a fraction of the windows → it is the minority
and the fit lands on the rest. ! This is ¬a defect in the check: the check answers *is the subtitle on the
speech*, and on average it is. The file is **wrong in a way the question does not ask about.**

### `SE-F2` — alass is closed

At the default split penalty it ignores 0.3–0.4 s steps; at penalties 2 and 0.5 it moved lines by tens of
seconds. ¬a tuning problem — the default is too stiff to see the step and the loosened settings are too
loose to refuse a mis-match. Recorded so it is ¬re-proposed. The plugin already dropped alass for other
reasons (*Why there is one engine*).

### `SE-F3` — per-line offsets are measurable, and noisy

Transcribing every minute of an episode (whisper `base.en`, temperature 0), matching transcript words to
cue text, and taking **offset = heard − cue start** per matched line gave ≈300–440 matched lines per
48-minute episode. The scatter of a single line is about ±250 ms; a median of *n* lines carries a standard
error of roughly 1.25·σ/√*n* → **a 22-line section is good to ≈±70–100 ms**, a 100-line one to ≈±30 ms.
! That arithmetic is why short sections are the least trustworthy and why `SE-F7`'s episode C failed.

### `SE-F4` — baselines behave, and the calibration under them is thin

Segmenting at a **120 ms** step threshold split two baseline episodes — episodes every other check passed —
into ≈200 ms sections: a **false positive**. At **200 ms** both baselines came back as one section while
the three bad episodes kept the same sections (smallest real step **224 ms**). ! **Two baselines is ¬a
calibration population.** Also: the same sweep held at 250 ms although a 224 ms step is among the final
sections. ∵ the prototype tests the step **once, on the parts of the split being made**; a later split
inside one of those parts is tested against its own sibling, ¬against the neighbour it ends up beside → final
adjacent sections can sit closer than the threshold. Whether the threshold should also hold between final
neighbours is a design choice, ¬settled → *Pre-implementation checks*, `SE-P2`.
! The margin between the chosen 200 ms and the smallest real step is **24 ms**; any change in the model's
timing scatter moves it.

### `SE-F5` — one jump per episode over-corrected

The first version looked for **one** jump and shifted everything after it. It produced plausible numbers
and was wrong: a block that *returns* (episode A: 9 minutes at +319 ms, then back) was treated as a step,
and the half of the episode that was fine was dragged with it. The two-cut block and the recursion are what
fixed it → `SE-D4`.

### `SE-F6` — the re-measure is partly circular

Stated in *The governing constraint*. Recorded as a finding ∵ the prototype's own re-measure on all three
episodes came back flat and that agreement was initially read as success.

### `SE-F7` — the three trial episodes, and what each says about the rule

| Episode | Sections found | Re-measure (speech) | Audio check, original → mended | Outcome under `SE-D1` |
|---|---|---|---|---|
| **A** | 3 (two cuts; a 9-minute block, +319 ms) | one section | drift 200 → **50** ms; strength 2.39 → **2.45**; the speech check went from *sections disagree* to *in sync* | **kept** |
| **B** | 5 (largest step ≈530 ms, on a 21-line section) | one section | shift 0 → 25 ms, **no drift change either way** — audio could not confirm | **thrown away** |
| **C** | 5 (two sections of only 22–23 lines) | one section | drift 175 → **400** ms; strength 2.31 → **2.04** — audio got **worse** | **thrown away** |

→ **The speech half agreed on all three** — it would have written all three. **The audio half disagreed on
two**, one by silence (B) and one by direct contradiction (C). Without `SE-D1` the plugin would have placed
a file the independent signal says is *worse* than the original. That is the case for the rule, from the
data, ¬from principle.

→ **C** is the shape the rule exists to catch: short sections give the least certain shifts, the
re-measure is flat regardless (`SE-F6`), and only a different signal sees the harm.
→ **B** is the shape the wording must settle: unchanged is ¬worse, and "at least as good" read literally would
keep it. The prototype outcome and the rule's intent say *cannot confirm → discard* → *confirm* is defined
below as **no worse on any measure and measurably better on at least one**. ! Whether that is the
maintainer's meaning is `SE-O1`.

### `SE-F8` — the trigger selects the files the audio half judges worst

The audio evidence is weak (strength ≲1.5) on exactly the episodes the cheap
trigger picks out. A weak reading before and after cannot show an improvement → many mends will end as
*cannot confirm* and go to replacement. That is the rule working as written, ¬a defect — but it sets the
expected yield of the feature, and the yield is ¬measured (`SE-P4`).

### `SE-F9` — the record store carries too little to trigger on

`SyncRecord` keeps `AlignedAtMs` and the stage outcomes; it does **¬** keep the audio check's strength,
onset source or drift. A trigger that reads strength needs those stored at verdict time, and rows written
before they existed cannot be triaged without re-measuring. → *Settings and state*, `SE-O4`.

### `SE-F10` — section shifts measured by the audio, whisper only locating

A second prototype pass took each section's **shift** from the audio instead of from the per-line speech
medians, and kept the speech segmentation only to **locate** the sections. Per section: every
`onset − cue start` within ±1.5 s, over one whole-track `silencedetect` pass (6–10 s per episode from a
network share), smoothed (σ 75 ms, 5 ms grid); the peak is the shift, confidence is the peak over the
highest rival more than 700 ms away. A section moves only when ≥20 cues, ratio ≥2.0, |shift relative to the
whole file| ≥150 ms, and the speech median agrees in sign and within 150 ms; the move is the section's peak minus the whole file's peak
(the first pass used `peak − 170`, which also moves a section by the title's own audio bias, `SE-F13`).

- **Agreement on known-good subtitles:** audio vs speech per span, sd 83 ms on 3-minute spans and 56 ms on
  10-minute spans, no constant bias. ffsubsync on the section's own audio was noisier (sd 78, weak below
  ≈25 cues); webrtc onsets were worse than silence onsets (sd 109).
- **It removes `SE-F6`'s circularity:** the shifts no longer come from the transcript, so a flat per-line
  re-measure afterwards is evidence, ¬an echo.
- **It refuses what the speech-only mend would have written:** on a section with little speech the fit is
  garbage (one read −830 ms against a truth near 0), and a ratio below 2 blocks it.
- → **Proposed for *The mend*: speech locates, audio sizes, both must agree.** This is `SE-D1` applied per
  section rather than per file.

### `SE-F11` — the audio-sized method on B and C, and three episodes from a second series

`SE-F10`'s method, re-run on the two trial episodes the speech-only mend lost, and on three more from a second
series (BluRay releases). In the second series the jumps were already in the release group's own subtitle;
the plugin's sync had improved the global fit and was blind to the sections (`SE-F1`).

| Episode | Before | Audio-sized mend | Outcome |
|---|---|---|---|
| **B** (again) | speech *sections disagree*; speech-only mend thrown away (`SE-F7`) | two sections, +465 and −355 ms | audio aligned 125 ms, strength 2.27; speech **in sync** → **kept** |
| **C** (again) | speech-only mend made the audio **worse** (`SE-F7`) | audio sized every section within noise (5–85 ms) | **no mend needed** — the speech sections were scatter, which the audio half had already said |
| **F** | plugin had synced it to 175 ms (*aligned*); per-line sections 739 ms apart | the first section's audio size disagreed with speech; only the last moved (−200 ms) | per-line re-measure still showed **two** sections → ¬placed |
| **G** | per-line spread 1164 ms | two sections moved (−240, +280 ms) | per-line re-measure flat; audio drift −50 → −25, strength 1.95 → 2.08; **but the 8-window speech gate still read *sections disagree*** (spread 884) → ¬placed |
| **H** | block of 21 lines: speech −530, audio −145 | no section agreed | **no mend** |

→ **F** is the case `SE-F1` predicted: *aligned* by the shipping check and still wrong by ≈0.7 s in part of the
episode.
→ **G** shows the two speech measures can disagree after a mend: the per-line re-measure is flat while the
windowed speech gate is not. Which one governs placement is ¬decided (`SE-P11`).
→ Yield so far, six distinct episodes: 2 kept (A, B), 1 needing no mend (C), 3 refused (F, G, H). That is
`SE-P4`'s number, still on far too few cases.
→ **Second series, two seasons** (move sized from the whole file's own peak, ¬`peak − 170`; all moves in one pass),
judged by `SE-D1` with the per-line re-measure as the speech half: 18 triggered episodes. 6 were one section on
the per-line measure (**no mend needed**: the trigger was window noise, `SE-F12`); 2 had no section where audio
and speech agreed (**no mend**); 10 were mended. Of the 10: **3 kept**; **2 w/ no outcome recorded**, so ¬counted
as kept or refused; 5 thrown away — a measure got worse or
tied (drift 0 → 25; strength 1.73 → 1.68; strength 1.36 → 1.27) or sections remained after the mend (two double
episodes, 3 and 7 sections; a second pass did not clear either). On another series, 2 more mends: one a tie,
one passing the per-line test but refused by the windowed speech gate (`SE-P11` again). **Yield: at least 3 of
12 mends, 3 of 20 triggers** — at most 5 of each, if both unrecorded mends were kept. The refused ones went to
replacement, where one more episode was fixed by a retimed copy of the
release's own text.

### `SE-F12` — the windowed speech check's *sections disagree* is mostly noise

Five episodes from two seasons of one series failed the 8-window speech check only on *sections disagree*
(window spread 604–1599 ms) with strong audio (strength 2.11–3.08, aligned) and a speech median within ±45 ms.
Measured per line over the whole episode (456–885 matched lines each), **every one was a single section**
(medians −43 to −29 ms, IQR ≈ ±150 ms), and the audio sized no section as off. **5 of 5 flags were noise.** A
window holds ≈20 matched lines, and with that per-line scatter one window in eight lands far out by chance.

- → Tier 1 cannot be the evidence for a mend, only the trigger for tier 2/3; and the trigger's false-positive
  rate sets the feature's cost more than its true positives do.
- → It is also `SE-P11`'s answer in waiting: the per-line measure, ¬the window spread, should decide placement.
  Episode G's refusal (`SE-F11`) was this same gate.

### `SE-F13` — the audio check's *typical lead* is title-specific

On one series, files that sit on the speech (speech median −85 to +92 ms, *in sync*) read **150–325 ms** on the
audio check, ¬around 170. Two episodes read **375** — just outside 170 ± 200 → *misaligned* — with speech medians
of −18 and −57 ms. Shifting them +205 ms made the audio *aligned* and moved the speech median to −223 and −262 ms:
**the shift the audio asked for would have made the subtitle ≈200 ms worse.** They were left alone.

- → The both-methods rule must ¬treat *audio aligned* as the goal when the speech disagrees by about the size of
  the title's own audio bias. Proposed `SE-R3`.
- ! Whether the shipping sync path makes the same move on such files (a +205 ms "fix" of a correct subtitle) is
  ¬checked here, and is worth checking on its own: it would be a defect of the existing verifier, ¬of this feature.

### `SE-F14` — provider candidates are mostly the same subtitle again

For three doubtful episodes of one series, 10 candidates were fetched from two providers. **4 were the release's
own subtitle again** (the file the live one was synced from): identical (1), or identical text with every time
moved by one constant: +60 s, +380 ms, and +31 s under another release group's name. The verifier tries a
constant shift anyway, so each would have re-found the same file at the cost of a full verification. → `SE-D6`
amended: a constant shift is the same subtitle.

The one candidate that **verified** (and replaced its episode) had the **same text** as the release's subtitle with
offsets running from −148 to +236 ms across the episode: the same transcript retimed to another rate. A second
such copy (offsets 6–101 ms) was judged and failed. → a digest must keep *same text, varying offsets* apart from
*same text, one offset* (`SE-P10`).

### `SE-F15` — the quota decides how far replacement gets

Two providers were used. One spends no download quota; the other has a daily limit, which was reached part-way
through (the server's log reports it; further fetches fail). The no-quota provider supplied 8 of the 10
candidates, including the one that verified. Once the limit is reached the remaining quota candidates wait for
the reset, and the same limit stops the plugin's **own** acquisition for the rest of the day. → order by cost and
treat *limit reached* as *paused* (`SE-R4`).

### `SE-F16` — a second mend pass can trade one measure for another

On episode F the first audio-sized pass left two sections; a second pass on the mended copy moved the middle one
(−135 ms). The result passed the placement checks (*aligned*, *in sync*) but its audio drift grew from −100 to
−225 ms against the **original**, so `SE-D1` threw it away. Without the comparison to the original it would have
been placed. → at most one extra pass, judged against the original (`SE-R5`).

## Design

### Where it runs

! **Not on the engine's path, and not on every scan.** The pipeline today is `Acquire → Convert → Sync →
Transform → Deduplicate` (`SubtitleStageKind`), each target ending in a `SyncRecord`. This feature adds a
**`Mend` stage after `Deduplicate`**, and proposes (`SE-R1`) that it runs as its **own bounded scheduled
task over placed sidecars**, ¬inline in the sync sweep:

- It is reached from **both** outcomes the audio check calls fine — a pre-sync `Skipped` (*already
  aligned*) and a post-sync `Synced` w/ an `Aligned` verdict. Inline, that is two call sites in
  `SyncOrchestrator`, one of which holds a sync permit for the length of an episode transcription. A task
  over placed files has one entry and its own concurrency budget.
- **After `Deduplicate`, on the survivors only.** Transcribing a file the deduplicator is about to remove is
  pure waste, and dedupe's own premise — *after syncing, identical text means redundant* — is undisturbed
  because the mend changes timing only.
- It is **never** consulted before the existing verdict. ! Like the second rung of the audio check
  (*Only `Inconclusive` consults it*), it can only act on a file that is already `Aligned`; it never
  turns a refusal into a write and never overrides a `Misaligned`.

! **This is the first feature that rewrites a subtitle the audio check called correct.** Every earlier write
path either fixed a refused file or filled a gap. The founding constraint — *a correctly synced subtitle is
never broken* — is therefore the constraint `SE-D1` exists to honour, and the plan does ¬get to argue a
low failure rate: a mend that the audio half cannot support is discarded.

### The trigger — doubt, in tiers

Each tier is reached only when the cheaper one leaves doubt, so the expected cost per library stays near the
first tier (`AS-D2`'s ordering, one level further down).

| Tier | Work | Reached when | Cost |
|---|---|---|---|
| **0** | the audio verdict already in hand | always | none |
| **1** | the speech check: 8 windows of 60 s, one per-window offset. ! Its *sections disagree* is noisy (`SE-F12`: 5 of 5 flags were one section per line) → a flag here means *measure further*, never *mend* | tier 0 is **weak** — strength ≲1.5 — **or** audio, speech and plugin verdicts **disagree**. ! ¬"onsets from `silencedetect` alone": in the prototype run every episode, good or bad, read from `silencedetect`, so that test selects everything | ≈8 min of audio |
| **2** | the dense speech check: **24 windows of 60 s** on the doubtful episode **plus 1–2 baseline episodes of the same season** | tier 1 fails **only** on *sections disagree* while its median sits near the check's target lead | ≈24 min of audio per episode |
| **3** | per-line measurement of the **whole** episode, segmentation, mend | tier 2 shows a **step** | the rest of the episode |

The dense windows exist to tell three shapes apart, ¬to find the cuts:

- **step** — window medians are piecewise-flat w/ a jump larger than the baseline's own spread → go to tier 3;
- **slope** — window medians trend w/ time → a **rate** error. ¬this feature's job (`ffsubsync`'s rescale and
  the stretch guard own rate); logged and left;
- **scatter** — spread no larger than the baselines' → noise; the episode is recorded `Clean` and ¬revisited
  until its inputs change.

! **Baseline episodes are the instrument's noise floor, ¬decoration.** They must be episodes of the *same
season* that passed every check w/ **strong** audio evidence, ∵ a baseline picked for convenience is the
mechanism by which a floor gets mistaken for a constant (`IDEA-VAD`, `audio-truth.mjs`). If a season has no
such neighbour, tier 2 does **¬** run and the episode is left alone.

### Change-point detection

On the matched `(cue start, offset)` pairs of tier 3:

1. **Clip** offsets to ±1 s around the episode median — beyond that is a mis-hearing, ¬a section.
2. **Best cut or best two-cut block** by reduction in sum of squared error, using prefix sums so every
   candidate is O(1) → O(*n*²) for the block search.
3. **Recurse** on every resulting section (binary segmentation) until nothing qualifies.
4. A split is **accepted only if all three hold**: (a) ≥ 20 matched lines each side; (b) adjacent section
   medians differ by ≥ `SectionStepMs` (200); (c) its gain **beats the best split of every one of 199 shuffled
   copies** of that stretch of offsets (a permutation test, fixed seed).
5. **Boundary placement**: between the two matched lines either side of the cut, at the **widest silence
   between subtitle lines** — a section should start where a scene would, ¬mid-line.

! (c) matters most: with 300–440 correlated, heavy-tailed offsets, the *best* split of pure noise always
looks like a split, and (b) alone cannot tell it from one — the 120 ms false positives of `SE-F4` are what
(b) alone does.

### The mend

- Each section is shifted by **(section median − episode median)**. ! The episode median is **¬changed**: the
  mend levels sections to it, so the global alignment the audio check already approved stays where it was.
- Only sections with **|shift| ≥ `SectionMinShiftMs` (100)** move; the rest are left byte-for-byte.
- Only **cue start and end times** are rewritten. Every other byte survives — BOM, line endings, text, markup,
  numbering. ! This is the property `SubtitleOffsetProbe` and the deduplicator's formatting axis already
  assume of a retime.
- A cue that now overlaps the next is trimmed to `next start − 1 ms`.
- **SRT only in the first version.** ASS/SSA store centiseconds and VTT differs in separator; ¬extend until
  the writer is proven against the SRT case (`SE-O5`).
- Written through the **normal placement path**: `BackupVault.Store` first, abandon on failure, then move,
  then a restorable record. ! Stored under a **`mend` label**: `Store` returns an existing destination rather
  than overwriting, and a `Retimed` record already holds a vault entry under this filename — the
  pre-*sync* original. Without a label the call copies nothing and the gate passes on someone else's bytes
  — the lesson `SubtitleDeduplicator` paid for (`duplicate`). The labelled copy is what makes a **mend-only
  undo** exist; `record.BackupPath` stays the true original that rollback restores.

### The both-methods rule — how `SE-D1` is enforced

The mend is produced **in scratch** and judged **before placement**. Nothing reaches the library until both
tests pass.

**① Speech re-measure.** Recompute offsets for the mended cues against the cached transcript (no new
transcription — *The governing constraint*). Pass = segmentation returns **one section**, **no cue was lost
or duplicated**, and the cue count equals the original's.

**② Audio check on the mended file** — the shipping `SyncVerifier`, same window plan as the original, same
detector(s). ! **Like for like**: a different plan or a different detector would make "at least as good"
meaningless. Pass requires **all** of:

- the verdict is still `Aligned` (centred bound);
- the drift between halves is **not larger** than the original's;
- the strength is **not lower**;
- **and** at least one of {drift smaller, strength higher} by more than the measurement's own repeatability
  (`SE-P5`). *Unchanged is ¬confirmed* (`SE-F7`, episode B).

! **If a mended section lies in no audio window, the audio half has seen nothing of it** → *cannot
confirm*. A mend whose changed cues the audio check never read is discarded, ¬waved through because the
unread part "did not get worse". Whether the plan should be extended to cover each mended section is
`SE-O3`.

**Either half fails → `SE-D1`'s consequence:**

1. The mended draft is deleted (scratch only).
2. The episode's subtitle is **replaced by acquisition**: the `IDEA-ACQUIRE` loop asks the installed
   providers, syncs each candidate, keeps only what the audio confirms. ¬new machinery.
3. ! **Order — proposed `SE-R2`, ¬decided:** the original is removed **only once a verified replacement is in
   hand**, ¬before. A literal *discard, then search* leaves an item with **no subtitle at all** whenever the
   providers have nothing that verifies — strictly worse than the subtitle that was right on average. The
   original is vaulted under a `discard` label and carries a restorable record, as every destructive path
   does (four steps: vault → abandon on failure → remove → restorable record).
4. ! **A replacement is gated by the ordinary audio check, ¬by this feature.** It has the same blind spot
   (`SE-F1`): a candidate timed to the same cut passes. Re-running the section check on every candidate would
   loop; one attempt per video hash is recorded and ¬repeated (*Settings and state*).
5. ! **An item that already has a file is ¬a gap** — discovery emits no acquire target for it. This needs the
   same shape `IDEA-ASR` already names for its *provisional* mode (`AS-D7`): a target that is offered
   *because* it has a file the plugin has distrusted. One mechanism, two callers; build it once.

### Replacement: never the same file twice (`SE-D6`)

**What `IDEA-ACQUIRE` does today, read from `SubtitleAcquirer`:** it does **¬** do this. The ledger
(`SyncRecord.AcquireAttempts`) is keyed by the **provider's subtitle id**, so it stops *one id* being bought
twice and says nothing about two ids carrying the same bytes. Each fetched candidate goes through the SDH
inspection and then `judge` (sync + audio check) — the expensive step — w/ no comparison against the live
file or against candidates already judged. The only dedupe-shaped code in the path is `SubtitleDeduplicator`,
which runs on the **placed** sidecars after the fact. → this is a **new decision**, ¬something to inherit.

- **Where.** Between the fetch and `judge`, beside the SDH inspection: the bytes are in hand, so the
  download is already spent (it cannot be avoided — only the provider's metadata precedes it) but the
  verification is not.
- **What is compared.** The **parsed cue list** — start, end and normalised text per cue — ¬the raw bytes:
  two providers re-encode, re-number, change line endings and add a BOM to one file. Reduced to one digest
  per candidate and kept in a per-run set seeded with the **live subtitle's** digest. Times enter the digest
  **relative to the first cue** (each cue's start and end minus the first start), so a copy moved by one constant
  hashes equal (`SE-F14`): the verifier's own constant-shift search would only re-find the same file. A copy whose
  offsets **vary** across the file (another rate, another cut) hashes differently and is judged: in the prototype
  exactly such a copy was the one that verified.
- **A candidate equal to the live subtitle** is the file being replaced → skipped as *already the distrusted
  file*, ledgered, and ¬counted as a verified refusal.
- **A candidate equal to one already checked** inherits that verdict and is ledgered under its own id w/
  the same outcome → the id is retired for future sweeps too.
- **Cost of the check:** a parse and a hash of a file of tens of KB (`SubtitleProfile.Read` already
  parses once per file). `SE-P10` proves the digest ignores encoding, numbering and a constant shift, and still
  separates a copy at another rate.
- **Order of candidates by cost** (`SE-F15`, proposed `SE-R4`): providers that spend no quota first, the
  quota-limited provider last; a provider's *limit reached* stops that provider for the run and leaves its
  remaining candidates for the next one, ¬counted as refusals.
- ! It belongs in `SubtitleAcquirer`, **shared by every producer of candidates** — this feature, `IDEA-ASR`'s
  provisional mode, and today's gap-filling — ¬in a section-specific copy. A fix to the loop that serves one
  caller is a fix to all.

### Interaction with the deduplicator and the *already aligned* skip

- **Deduplicator.** `SubtitleSimilarity` scores content and formatting, **ignoring timing**, and a mended file
  has the same words and the same styling as its original → it scores 100% against any other sidecar that
  was its twin. ! Dedupe's premise is that both are correct after syncing; a mended file and an unmended twin
  are ¬equally correct. Running `Mend` **after** `Deduplicate` keeps this from arising inside one pass. It can
  still arise **across** passes: a later pass sees a mended survivor beside a newly arrived file of the same
  text and ranks by `CreationTimeUtc`. → the mended file must keep its creation time through placement, which
  is a **pre-implementation check** (`SE-P7`), ¬an assumption.
- **The skip.** A `Skipped` (*aligned*) or `Synced` row whose fingerprint still matches is never revisited, so
  an `Aligned` episode would **never reach** the mend stage by the normal path. The stage keeps its own
  outcome on the record — `Clean | Mended | Discarded | Unmeasurable` — keyed on source hash, video hash and a
  `SectionRevision` (like `CheckRevision`, bumped whenever the segmentation or the rule changes what it
  would write). A mended file is re-fingerprinted after placement, as any in-place write is, so the sync
  stage does not re-run the engine against its own output.
- **Retroactivity.** Enabling the setting on an existing library cannot triage rows that predate stored
  strength (`SE-F9`). Choices in `SE-O4`; the default is **new verdicts only**, ¬a library re-measurement.

### Could the audio alone locate the steps?

**Open — a bench question, ¬a claim.** If onsets could find the steps, the feature would not need ASR for
detection (only, perhaps, for corroboration), would cost seconds instead of minutes, and — importantly —
`SE-D1`'s two methods would then be *both* audio-derived and no longer independent. So the question has two
edges.

What is known: `IDEA-VAD` measured a lone 90 s window's fit beating its rival ratio in **9 of 40** cases
(*not a usable signal*), and `N5` ruled out more, shorter windows. Those results are about **one fit per
window**. What is ¬measured is **per-cue gaps** — the pairing `audio-truth.mjs` already makes (decisive cues:
isolated, one clean onset) — taken over the **whole** track rather than a sample, then segmented exactly as
above. Its standard error is the one the project already uses: SE(median) ≈ 0.93·IQR/√pairs. On aligned
titles IQR ran 130–300 ms; with ≥100 decisive pairs a section median would be good to tens of ms *if* the
pairing yields that many per section, which on the mixes where `silencedetect` is starved it does not
(*Coverage is ¬uniform across buckets*).

→ A bench: whole-track `silencedetect` and webrtc onsets → per-cue gaps → the same segmentation → compare
the sections to the ASR segmentation on episodes A, B and C and on the baselines (`SE-P6`). Do ¬build
detection on it before that. ! A result that works only on titles whose audio already measures is a result
on the titles that needed it least.

## Settings and state

Proposals — **every one is an ask, ¬a fix.** *Ask before adding, removing or restyling anything on the config
page* — describe what the user would see and wait.

| Proposed | Default | Meaning |
|---|---|---|
| Enable section checking | **off** | the feature exists only when the speech payload is also enabled (`IDEA-ASR`) |
| Mend, or report only | report | *report* logs what would have been mended and discards the draft, ∵ the first runs should be read before they are trusted |
| Episodes per run | small | hard cap; the task stops, ¬overruns, and resumes next run |
| Replace by download on failure | on, when enabled | `SE-D1`'s second half; the user may keep the original instead (`SE-O2`) |

- **Constants, ¬settings**: `SectionStepMs=200`, `SectionMinShiftMs=100`, minimum 20 lines a side, 199
  permutations, the clip, the tier thresholds. ∵ a user-lowered step threshold is a false-positive dial and
  the failure is silent (the same reasoning that holds `DedupeThreshold` and `AlignedWithinMs` fixed).
- **State on `SyncRecord`** (new fields, ¬a new store): the audio verdict's strength and onset source
  (`SE-F9`), the `Mend` stage outcome, `SectionRevision`, and the `mend`/`discard` backup paths. ! A record
  carrying a `BackupPath` is the only pointer to its vault copy → the **status-panel rule** applies: stale
  means uncounted, ¬necessarily deleted.
- **Status panel.** *The UI may lag. It may never lie.* A mended file must land in an **existing** category
  and ¬be counted as a sync; a discarded-and-replaced episode must ¬be counted twice (once discarded, once
  acquired). Where exactly is an open question (`SE-O6`), ¬a detail — it is how `FAILED` once disagreed w/
  *failed*.
- **Dry run.** *Dry run locks every effect observable outside the plugin's own record store.* A local
  transcription is CPU and scratch — ¬an external effect — but the **payload and model fetch** is a network
  request and the replacement search spends a provider allowance → both locked. The report reads *would
  transcribe / would mend / would search*, ¬*would download*.
- **Logging.** One Information line per outcome — item, key, tier reached, sections found w/ line counts and
  shifts, both half-verdicts, and the **reason** a mend was discarded (*speech: n sections remain* ·
  *audio: drift 175→400, strength 2.31→2.04* · *audio: unchanged, cannot confirm* · *audio: mended cues
  outside every window*). ! Subtitle **content** is never logged; times and counts only. Without the reason,
  *which half refused* is exactly what the next investigation needs.

## Cost

Arithmetic from `AS-F7`'s measured throughput on a laptop-class x64 CPU at 8 threads — ! ¬the server, which
is `AS-P4` — and from the prototype's window counts. Nothing below is a measurement of this feature.

| Step | Audio | `small.en` (4.7×) | `base.en` (13.3×) |
|---|---|---|---|
| Tier 1 — 8 × 60 s | 8 min | ≈1.7 min | ≈0.6 min |
| Tier 2 — 24 × 60 s, the doubtful episode | 24 min | ≈5 min | ≈1.8 min |
| Tier 2 — one baseline | 24 min | ≈5 min | ≈1.8 min |
| Tier 3 — the remaining half of a 48-min episode | ≈24 min | ≈5 min | ≈1.8 min |
| ① re-measure | none — cached transcript | ≈0 | ≈0 |
| ② audio check on the mended file | the shipping plan | seconds | seconds |
| **Worst case for one doubtful episode** w/ two baselines | 104 min | **≈22 min** | **≈8 min** |
| The same w/ one baseline | 80 min | ≈17 min | ≈6 min |

**Measured on the prototype** (faster-whisper `base.en`, int8, CPU; an 8-core desktop CPU; media on a network
share; 48-minute episodes):

| Step | Time |
|---|---|
| Speech pass, 60 s windows, 6 threads | ≈1.8–2.3 min per episode (≈3 s of model and ≈1.1 s of ffmpeg seek-and-cut per window) |
| Same, 16 threads | no gain over 6 |
| Whole track in one pass, voice-activity filter on | ≈82 s of model + ≈20 s for one extraction (≈35× real time) |
| Whole-track `silencedetect` onsets (audio sizing, `SE-F10`) | 6–10 s |
| Full mend: speech pass, sizing, re-measure, audio check of the copy | ≈4–5 min |

- ! The table above this one (≈8 min worst case on `base.en`) is in line with these figures; the ≈22 min line is the
  `small.en` worst case with two baselines, still unmeasured on server hardware (`AS-P4`).
- **Cheaper without a GPU:** extract the audio **once** to scratch and cut windows from it (≈25–30% of the
  windowed time is repeated seeks over the share), or transcribe the whole track in one pass. Both apply to
  `IDEA-ASR`'s payload as much as to this feature.
- **GPU: ¬a phase-one option, now measured as well as argued** (`AS-F2`). CTranslate2 (faster-whisper) runs
  only on NVIDIA CUDA, plus ≈1 GB of cuBLAS/cuDNN; the test server's only GPU was an Intel one, which
  CTranslate2 cannot use and which Jellyfin was already using for transcoding. whisper.cpp's Vulkan or
  OpenVINO backends could reach such a GPU, but that is a different build of the payload, ¬a flag. Recorded
  so the question is ¬re-opened without new hardware or a new backend.
- **The transcript is cached for the episode's run, in scratch, and the dense windows are a subset of the
  whole-episode pass** → tier 3 transcribes only what tier 2 did not. Persisting it across runs is `SE-O7`.
- ! **The prototype ran `base.en`; `IDEA-ASR` pins `small.en` and a multilingual `small`** (`AS-D8`). Per-line
  timing scatter is a property of the model → `SectionStepMs=200` and the ±250 ms figure were measured on
  the **wrong model**. This is a pre-implementation check, ¬a footnote (`SE-P1`).
- Against `MaxConcurrentSyncs` and `AdaptiveConcurrency` this is another transcription-scale unit of work
  (the `-t`/`-p` row of `IDEA-ASR`'s argument table): both must be bound to the same budget, or one doubtful
  episode starves a sweep.
- ! **A library-wide run is ¬acceptable.** A 48-minute episode at tier 3 plus two baselines is ≈22 minutes of
  the whole CPU on `small.en`; a 20-season library is days. → the tiering, the per-run cap, off by default,
  and a trigger that is **doubt**, ¬coverage.
- **Replacement is the second cost**, and the larger one when it happens: a failed mend costs the whole
  ladder *and then* a provider search against a finite allowance. The expected rate of that outcome is what
  `SE-P4` must produce before the feature is worth building.

## Pre-implementation checks — before any code is written

| # | Check | Why it blocks |
|---|---|---|
| `SE-P1` | **Re-measure the per-line offset scatter and the step floor on the pinned payload** (`small.en`, whisper.cpp per-token times from `-ojf`, windows via `-ot`/`-d`) — ¬the prototype's `base.en` | `SE-F3`, `SE-F4`. Every threshold here was fitted to another model's timing |
| `SE-P2` | **A wider calibration population** than two baselines: enough known-good episodes, across genres, release types and audio mixes, to put a **false-positive rate** on the 200 ms threshold, reported w/ its interval, ideally on the existing benches (`verifycheck`, `vadcheck`, `asrbench`) and in the style of the standing wrong-title control — a fixed, deliberately run, non-zero-exit matrix. Also **decide whether the step threshold binds final neighbours** (`SE-F4`) | `SE-F4`. 24 ms of margin on two baselines is ¬evidence |
| `SE-P3` | **A synthetic harness**: take known-good cue lists, **inject** known steps and blocks of known size and section length, add scatter resampled from real baseline residuals, and report detection and false-positive rate against section length (20–200 lines) and step (100–600 ms). No media | `SE-F3`. The 22-line failure of episode C should be *predictable* from the harness before it is seen in the field |
| `SE-P4` | **The rule proved on cases like A, B and C** — more of them. Count how often the audio half **confirms**, **cannot confirm** and **contradicts**; the confirm rate is the feature's yield | `SE-F7`, `SE-F8`. If confirms are rare the feature is a replacement generator, and that is a different cost story |
| `SE-P5` | **The audio half's repeatability**: re-score one unchanged file with a different but equivalent plan seed (and on a copy shifted by 0 ms) and record the spread of drift and strength. "Measurably better" is defined as beyond that | `SE-D1`, `SE-F7` (B). The 2.39 → 2.45 move in episode A is ≈ the size of the noise the definition must clear — it was kept on its drift figure, 200 → 50 |
| `SE-P6` | **The audio-only bench** — whole-track onsets → per-cue gaps → the same segmentation, scored against the ASR segmentation | *Could the audio alone…* |
| `SE-P7` | **Creation time survives placement** of a mended file in overwrite mode, on Windows and Linux | *Interaction w/ the deduplicator* |
| `SE-P8` | **Mended sections vs audio windows**: for A, B and C, which mended cues the shipping plan actually read | `SE-O3`, the *cannot confirm* branch |
| `SE-P10` | **The cue digest** (`SE-D6`, `SE-F14`): identical across re-encoding, BOM, line endings, renumbering **and a constant shift of every cue**; different for the same text whose offsets vary by more than a few ms across the file (another rate); and a fixture of the observed shape — live file, a candidate equal to it, two equal to each other — judged **once** each | *Replacement: never the same file twice* |
| `SE-P11` | **Which speech measure gates placement**: the per-line re-measure (one section) or the windowed speech check (*in sync*). Episode G passed the first and failed the second. Measure both on mended and known-good files and choose one, with its reason | `SE-F11` (G) |
| `SE-P9` | **Byte preservation**: the writer against fixtures w/ BOM, CRLF, LF, mixed endings, multi-line cues and cue numbers — output differs from input **only** in timestamp digits | *The mend* |

## Implementation checklist — ¬to be started before the checks above pass, and ¬before `IDEA-ASR`

1. `SectionSegmenter` — pure: matched offsets in, sections out; prefix-sum cut and block search, recursion,
   clip, permutation test w/ a fixed seed. No I/O, so a harness reaches it directly.
2. `SectionMender` — pure: cue text + sections in, cue text out; start/end digits only; overlap trim.
3. The tiered trigger and the stored verdict fields on `SyncRecord` (`SE-F9`), w/ the `SectionRevision` stamp.
4. The two-half judge — speech re-measure over the cached transcript, audio check via the existing
   `SyncVerifier` on the same plan — returning a result that names **which half** refused.
5. The `Mend` stage, the `mend`/`discard` vault labels, and the replacement hand-off to the acquire loop,
   w/ the discovery shape shared w/ `IDEA-ASR`'s provisional mode.
5a. The cue-list digest and per-run seen-set in `SubtitleAcquirer`, before `judge` (`SE-D6`), shared by all callers.
6. The bounded scheduled task, per-run cap, concurrency tied to the existing budget.
7. Harness `sectioncheck/`, linking the real segmenter, mender and judge: injected steps and blocks, a flat
   control, a short-section case (episode C's shape), both halves disagreeing in each direction, and
   *unchanged → discard*. Mutation-prove each case, as `verifycheck` does.
8. Bench `sectionbench/` for `SE-P1`–`SE-P6` against local media (inputs machine-local, results untracked —
   they name titles).
9. Status panel, `README.md` line per setting, `ARCHITECTURE.md` section. ! `verify.ps1` before any commit,
   and the config-page ask before any of it reaches the screen.

## Open questions for the maintainer

| # | Question |
|---|---|
| `SE-O1` | ~~What is "at least as good" on a tie?~~ **Answered by the maintainer's own call on episode B**: audio unchanged → thrown away. A tie is discarded; *no worse on any measure and measurably better on at least one* is the reading. Open only in how "measurably" is set (`SE-P5`) |
| `SE-O2` | **Replace, or keep the original?** When a mend is thrown away, `SE-D1` sends the episode to download replacements. Should the original stay when **no** candidate verifies (`SE-R2`), and should a user be able to choose *keep the original, do nothing* as the failure behaviour? |
| `SE-O3` | **Should the audio plan be extended to read each mended section** (extra windows inside every section whose shift is ≥100 ms), so the audio half can say something about the cues that changed? It costs decode and it moves the audio check off *like-for-like* against the original. |
| `SE-O4` | **Retroactivity.** Store strength/source on new verdicts only (default), or allow a one-off, capped re-measure of existing `Aligned` rows to build the candidate list? |
| `SE-O5` | **Formats.** SRT only for the first version — acceptable, or must ASS/VTT be in? |
| `SE-O6` | **Where a mended or replaced episode sits on the status panel**, w/out adding an axis and w/out counting it as a sync or counting a replacement twice. |
| `SE-O7` | **Persist the transcript?** Re-running the ladder after a setting change re-pays up to ≈22 minutes of CPU on `small.en`; storing a per-video transcript costs disk and holds text derived from the media on the config volume. |
| `SE-O8` | **Baseline episodes** — strong-evidence neighbours in the same season only (this plan), or any episode of the same release? Seasons of a few episodes may have none. |
| `SE-O9` | **Should a user-set unmarked file ever be mended in place**, or should a mend always land beside the original as a marked file (`Created`) until the maintainer has seen the report-only output? In-place is the only form Jellyfin plays immediately (*An in-place retime is deliberately left unmarked*). |

## Proposed, ¬decided

| # | Proposal | Why it is only a proposal |
|---|---|---|
| `SE-R1` | Run as its own bounded scheduled task over placed sidecars, ¬inline in the sync sweep | One entry point and its own budget, but a second write to a file the sweep already wrote |
| `SE-R2` | **Remove the original only after a verified replacement is held**, ¬at the moment the mend is refused | Adds a state (*distrusted, still present*) discovery does not have; `SE-D1` says *discard*, and this changes when |
| `SE-R3` | **Judge the audio half against the title's own passing episodes**, ¬only the fixed 170 ± 200 band: a file whose audio shift sits at the edge of the band while the speech median is near 0 is read as the title's bias, and ¬shifted | `SE-F13`. Needs a per-title store of passing shifts, and a rule for a title with too few passes |
| `SE-R4` | **Order replacement candidates by quota cost** and treat a provider's *limit reached* as *paused*, ¬*refused* | `SE-F15`. Depends on knowing which providers spend quota; `AdditionalDownloadProviders` today is a list, ¬a cost model |
| `SE-R5` | **At most one extra mend pass**, judged against the **original**, ¬against the first pass | `SE-F16`. A second pass can trade one measure for another; judging against the first pass would let drift creep |

## Honest limits

- **The re-measure proves nothing about shift size** (*The governing constraint*). Everything that says the
  shifts are *right* is the audio half, and that half reads the **thinnest** evidence in the library.
- **A mend is kept on a minority of triggered episodes.** The audio-sized method keeps 2 of the first 6 (A and B;
    the speech-only one kept A alone) and at least 3 of the next 20 (`SE-F11`). `SE-P4` must say whether the
  minority is worth the ladder.
- **Short sections cannot be trusted** (`SE-F3`). The 20-line floor is a minimum, ¬a guarantee; a 22-line
  section's shift is good to ≈±70–100 ms, and the mend moves it by a number that size or larger.
- **The calibration is two baselines and three bad episodes, one season, one model** (`SE-F4`, `SE-P1`,
  `SE-P2`). The 200 ms threshold has 24 ms of margin on it.
- **A distrusted original can be replaced by something no better.** Providers may carry only the cut the
  file was timed to (`SE-F1`), and the ordinary gate cannot tell (*The both-methods rule*, 4).
- **This feature is only as available as `IDEA-ASR`.** It inherits CPU-only Linux, the multilingual-model
  gap (`AS-D8`) and the ≈930 MiB of weights.
- **Audio-only detection is unmeasured** and may make the ASR dependency unnecessary for detection — or
  make `SE-D1`'s two methods one.

## Rejected alternatives

| Option | Why |
|---|---|
| Hand it to `alass` w/ a tuned split penalty | `SE-F2` — too stiff to see the step, or loose enough to scatter lines by tens of seconds |
| One jump per episode | `SE-F5` — over-corrected; the block that returns was dragged along |
| Place the mend when the speech re-measure is flat | `SE-F6`, `SE-F7` (C) — flat by construction; would have written a file the audio calls worse |
| Place the mend when **either** method is satisfied | The rule `SE-D1` rejects: a disjunction lets the weaker reading win (*the operator*, `IDEA-VAD`) |
| A lower step threshold (120 ms) | `SE-F4` — split two good baselines |
| Run the ladder over the whole library | *Cost* — days of CPU for a population the trigger is meant to cut to a few |
| A second ASR route for this feature | `SE-D2` — one pinned payload, one gate, one place the model's timing is characterised |
| Re-transcribe the mended file for the re-measure | Pure cost: the transcript does ¬depend on the subtitle (*The governing constraint*) |
