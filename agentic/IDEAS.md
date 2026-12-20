# Ideas

Unscheduled features live here until they are specified.

## `IDEA-VAULT` — backup vault explorer

A page listing what is in the backup vault: each backed-up subtitle, the item it belongs to, its
language and flags, when it was taken, and why (overwritten, or removed as a duplicate). Restoring
one is a single click, and the restored file is **not** overwritten by the plugin again.

Most of the data is already there — `SyncRecord` carries `ItemName`, `BackupPath`, `Provenance`
and `UpdatedUtc`, and `BackupVault.Restore` is the same call rollback makes. Listing and restoring
is close to mechanical.

**The unshaped part is "will not get overwritten".** A plain restore is undone by the next scan:
the file is discovered, its fingerprint no longer matches the record, and it is synced again. So
this needs a way to pin a subtitle as user-chosen, which does not exist:

- Where does the pin live — a flag on `SyncRecord`, or a separate set keyed by path? A record is
  currently keyed by `(ItemId, TargetKey)` and is rewritten by each pass.
- Does a pin survive the file being edited or replaced by a downloader? Pinning by path outlives
  content; pinning by hash does not.
- Does "clear database" drop pins? Doing so silently un-pins everything the user chose.
- What does the pin do to discovery — skip the target entirely, or process it and refuse to write?
  The second still burns a sync per scan.
- How is a pin removed once set?

Until those have answers this is a page over a store that cannot honour the promise its main
button makes.

## `IDEA-SUBCONV` — convert MicroDVD `.sub` instead of refusing it

`ffsubsync` reads `.srt`, `.ass`, `.ssa` and `.vtt`. A text `.sub` is MicroDVD, which it does not
read, so discovery now marks such a sidecar unsupported and leaves it alone. That was acceptable
while `alass` was in the chain — it was the one engine that read MicroDVD — and became a real gap
the moment the chain collapsed to one engine.

**No new dependency is needed.** `seconv` is already pinned, already downloaded on demand, and is
Subtitle Edit's own conversion CLI; `seconv <input> subrip --outputfilename <out>` is the same call
shape the OCR and HI-strip stages already make, minus `--ocr-engine`. MicroDVD is a Subtitle Edit
format, so this should be a text-to-text conversion needing neither Tesseract nor a bitmap path.

**Step one is to verify that**, because it has not been. Run `seconv` against a real MicroDVD file
and confirm it emits cues. If it does, the rest is wiring an existing stage to a new trigger.

What is unshaped:

- **Which stage does it.** `Convert` currently means OCR, gated on `ConvertImageSubtitles`, and
  reports itself that way in the status panel. A text conversion under an OCR-named switch is a
  lie to the user, but a second stage duplicates the machinery.
- **Whether it is opt-in.** OCR is opt-in because it is slow and needs Tesseract. This is neither,
  which argues for always-on — but always-on changes what a scan touches without the user asking.
- **Frame rate.** MicroDVD cues are frame numbers. The declared header rate is optional and often
  absent or wrong; the fallback is the video's rate, which the conversion would have to be handed.
  Getting this wrong stretches the whole file, and the result still parses.
- **What is written back.** The synced output would be `.srt`, so `Overwrite` mode cannot overwrite
  the `.sub` it came from. That collides with the write-mode contract in a way OCR sidesteps only
  because image tracks were never overwritable in the first place.

The same conversion would also retire the last use of `SubtitleContent`'s MicroDVD reader, which
was deleted when `.sub` support was dropped.

## `IDEA-ASR` — transcribe the audio where downloading has not produced a subtitle

> **Shaped → `agentic/plans/IDEA-ASR.md`.** That file carries the verified research
> (`AS-F1`–`AS-F6`), the decisions (`AS-D1`–`AS-D7`), the pre-implementation checks and the
> rejected alternatives. Read it before adding to this entry. ! **The route and the role are
> decided there** — pinned payload, both roles, oracle as a fallback rung — and the *What is
> unshaped* list below is kept as the argument those decisions answer, ¬as open work.

Where a wanted language has nothing and the providers have not filled it, read the audio with
speech recognition and make a subtitle out of it. `IDEA-ACQUIRE` shipped the gap-filling loop;
this is what happens when that loop comes back empty.

**Prior art, checked rather than assumed.** [whisper-subs](https://github.com/GeiserX/whisper-subs)
is an actively developed Jellyfin plugin doing exactly this with whisper.cpp, and
[subgen](https://github.com/McCloudS/subgen) does it as an external webhook service. → *can a
Jellyfin plugin do this* is answered, and the only question worth an entry is whether **this**
plugin should, and in what shape.

### ! The audio check cannot judge the result

The third invariant — *nothing unconfirmed by the video's own audio reaches the library* — holds
∵ a downloaded file may be another show's and the audio is an **independent** witness. A transcript
is ¬independent: its cue times are derived from that same audio, so they sit on the speech **by
construction**, hallucinated words included. `SyncVerifier` would confirm a degenerate read as
confidently as a good one. That is `Z3` — the engine agreeing with itself — raised and refused
twice already, arriving here from a third direction.

→ on this path the invariant offers **zero** protection, and something else has to. ! This is the
difficulty of the whole idea, ¬a detail of it. An ASR subtitle arriving through the existing
acquire loop would be handed to the same gate and **sail through it**, which makes the gate vacuous
for the one producer it cannot assess. Any route that reuses the loop has to know which producer
made the file.

### The transcript as an oracle, which may be worth more than the subtitle

**Decided: both roles, w/ the oracle as a fallback rather than a default.** The transcript is
shipped as a last-resort subtitle *and* read as evidence — but the existing check runs first and
the transcript is consulted **only where it has already abstained**.

! **A third rung, ¬a replacement.** `silencedetect` → `webrtcvad` → transcript, each reached only
on `Inconclusive`. That is the ladder `ScoreAsync` already implements, extended by one, and it is
what answers the cost objection below: transcription fires on the population that has failed to
measure **twice**, ¬on the library. The two standing rules of the second rung carry over unchanged
— a `Misaligned` reading ends the check where it stands, and the fallback is **post-sync only**, ∵
a pre-sync verdict from a new detector can *subtract* writes rather than only add verdicts.

`IDEA-VAD` asks for exactly *a speech track, not a verdict*. A transcript is that, plus words. The
two halves are ¬equally valuable:

- **Onsets — real, but the gain is over `webrtcvad`, ¬over `silencedetect`.** The second pass
  already shipped: `AssyVadOnsets` settles calibration title B and still reaches no verdict on titles A or
  C. So the open question is narrow — does a recognition model beat `webrtcvad` on that
  residual? Plausible ∵ a lightweight detector degrades over a laugh bed and score where an ASR
  encoder does not, but **unmeasured**, and `IDEA-VAD` already names the test that would settle it.
  ! The cost is the objection: a 4–16 × 90 s plan is 6–24 minutes of audio to transcribe against
  2–6 s to sample it today.
- **Words — ¬circular, and the prize.** The circularity above applies to judging ASR's *own*
  output. It does **¬** apply to judging a **downloaded** subtitle against a transcript: a
  provider's human-authored file and a model reading the audio are two independent sources, and
  comparing their **text** answers the one question nothing in the plugin can currently ask — *is
  this subtitle even for this episode?* `CLAUDE.md` states that gap outright: the check refuses a
  wrong-title match **by abstention, ¬detection**. Text overlap converts it to detection. It also
  works where onsets are blind — a mix that defeats `silencedetect` does not stop dialogue being
  transcribed, and a text comparison is timing-independent.

! **The words survive delegation; the rest does ¬.** A generated `.srt` carries text, so the
wrong-title comparison works against any producer's file. Confidence metadata, word-level
timestamps, and transcribing on demand for the *check's* own purposes all require the recognition
to run under this plugin.

### Where the recognition runs — **decided: a pinned payload**, after delegation was found blocked

Handing the work to whisper-subs as another entry in `DownloadProviders` **does not work**:
it does ¬implement `MediaBrowser`'s `ISubtitleProvider`. Its `Providers/ISubtitleProvider.cs` is
its own internal seam over transcription backends, and it delivers by writing a `.generated.srt`
sidecar and refreshing the item. It is therefore invisible to `ISubtitleManager` → invisible to the
acquire loop. Two things it could mean instead, neither free:

- **Call its REST API.** Admin-elevated endpoints under its own plugin route. Cross-plugin coupling
  to a private, unversioned surface, and it needs a credential this plugin has no store for.
- **Recognise its output.** Discovery already scans sidecars → a generated file could be adopted
  with its own provenance and gated. Zero coupling, but the plugin no longer controls **when**
  generation happens → the download-then-generate ordering below is unreachable, ∵ that ordering
  requires this plugin to decide the moment the budget is spent.

! **Triggering is what the ordering needs.** Any shape where this plugin decides *now generate*
requires either a payload of its own or a call into another plugin. Adoption alone cannot deliver
it. → the shipped-subtitle half and the oracle half do not want the same answer here, which is
part of why the role below is still open.

**If it were a payload**, the pinning model mostly fits and three frictions are specific: prebuilt
whisper.cpp binaries are published only on rolling build tags, ¬on the stable `v1.x` releases
(`v1.9.3` carries no assets); the archives cover `win-x64`, `linux-x64` and `linux-arm64`, but the
**GPU builds are Windows-only** → a pinned payload is CPU-only on the commonest deployment; and the
weights are a second host at a different order of size to anything fetched today, against a
`PayloadStore` that keys its cache on version and never re-hashes. Upstream's throughput figures
are **unmeasured here** and would have to be, on the field library, before any of it is costed.

### The budget becomes a total, and downloading has to be able to stop

Today `MaxDownloadsPerItem` bounds fetches **within one acquire run**, and across runs `BudgetSpent`
counts only the ledger attempts inside the `RetryDownloadsAfterDays` window — returning 0 outright
when that setting is 0. → each sweep buys up to N *fresh* candidates, for ever, and the item is
never finished with downloading.

With generation enabled that inverts: **the same number becomes a lifetime ledger count per item**
— spend N ever, then generate. Plus a setting, **off by default**, that keeps today's behaviour
instead and exhausts every candidate the providers will offer before generating anything.

- ! **A lifetime cap overrides `RetryDownloadsAfterDays`**, which exists precisely to buy again
  later. That setting stops meaning anything for a capped item, and the config page would be
  carrying two settings that contradict each other on the same row.
- ! **The cap must ¬apply to the generator itself**, or the fallback is capped out before it is
  reached. → the budget has to distinguish producers, which is the same requirement the vacuous
  gate raises above. One mechanism, two callers.
- **"Exhausted" is ¬a state a provider can assert.** The honest reading is *a sweep returned no
  unledgered candidate*, which a later upload silently falsifies.
- **Whether a generated subtitle ends the item is a setting**, ¬a baked-in decision: terminal
  (the gap is closed, no further searching, ever) against provisional (the file fills the gap now,
  later sweeps still search, a verified download replaces it). ! Note what the terminal reading
  costs — placing the file closes the language gap, so discovery stops emitting an acquire target
  and downloading stops **permanently**, which is the default outcome unless provisional is built.

### What was unshaped

! **Resolved in the plan.** Kept as the argument the decisions answer, ¬as open work.

- **The role.** → `AS-D1`/`AS-D2`: both, with the oracle as a fallback rung rather than a default.
- **What gates a generated subtitle.** → `AS-D4`, and ! the plan corrects the premise: the signals
  are only **half** reachable. Per-token probability is emitted; **no-speech probability and average
  log-probability are ¬emitted at all** — they are decoder *inputs*, not reported outputs. The gate
  is therefore a *text-level* degeneracy detector over the finished file, a sibling of
  `SdhDetector`, plus aggregated token probability and tightened decoder thresholds. → `AS-F4`.
- **Language.** Recognition produces the language that is **spoken**; the translate task goes to
  English and nowhere else. → *generate Dutch for an English film* needs a translation step that
  does not exist here, and the setting has to say so or it promises what it cannot do.
- **Naming, provenance and rollback.** A generated file is `Created`-like but not identical — it is
  regenerable, where a download is not. `SubtitleProvenance` has three values and the marker rule
  turns on what the plugin **created** → a fourth value is plausible, and the marker question is
  whether an adopted file another plugin wrote may carry it. ! It may ¬— the marker names what
  *this* plugin created, and rollback deletes on it.
- **The settings count.** Enable, lifetime-versus-exhaust-first, terminal-versus-provisional,
  language, model or endpoint — five before anything is built, on a config page that already
  carries the acquire feature's own. ! Any of them reaching the screen is an **ask**, ¬a fix.
- **Where it stops being an idea.** The budget change alone touches `SyncOrchestrator`,
  `SubtitleAcquirer` and the record ledger → the moment the role is decided, that half is a plan
  section rather than an entry here.

## `IDEA-VAD` — a real voice-activity detector inside the plugin's own check

> **Implemented → `agentic/plans/IDEA-VAD-(DONE).md`.** That file holds the decided
> semantics, the measurements, and the open questions. Read it before adding to this entry.

The audio check finds speech with `silencedetect` at a fixed −30 dB, and on a sizeable slice of the
library it returns nothing at all. That population is now well characterised and it is **not** a
tuning problem: V9 tried an adaptive threshold, V10 tried spectral-flux onsets, X3 tried tripling
the onset supply, N5 tried more and shorter windows. All four are `[R]` in `AUDIT.md`, and V9 and
V10 reached the same root cause from opposite directions — these mixes carry no silence between
lines, so no level threshold and no onset detector isolates speech.

**What makes this worth an entry rather than another threshold attempt**: `ffsubsync` already
carries a trained VAD, and V11 showed it sees what we cannot — calibration title C, which our check
cannot measure at any threshold by either method, separates 11× on the engine's score. The detector
exists and works on exactly the titles that defeat us. What we cannot do is *use* it: the engine
reports only its verdict on **its own** alignment, and V11's animated-series row is the proof that
this is not a substitute — 49.5 a second, inside the honest range, while applying a bogus PAL
stretch. A high score is the engine agreeing with itself. See Z3, raised and refused a second time
at the twenty-seventh pass.

So the idea is narrow and specific: **get a speech track, not a verdict.** If the plugin could
obtain per-frame speech probability for the video, `Score` would keep its whole existing shape —
sweep, hit floor, rival ratio, half-against-half drift — and only swap what supplies the onsets. It
stays an independent check rather than the engine grading its own homework.

What is unshaped:

- **Where the VAD comes from.** `ffsubsync --vad` selects a detector but is not known to emit the
  track. If it cannot be made to, this is a new payload — and every payload is a pinned version, a
  per-RID download, a lock entry and a `verify.ps1` row.
- **Whether it is worth the decode.** A VAD pass is far more expensive than `silencedetect`, and the
  check already reads sampled windows rather than whole audio for that reason. Does the sampling
  plan survive, or does a VAD want the whole track?
- **What the gates become.** `MinimumHits`, `MinimumHitShare`, `PeakRatio` and `RivalRatio` were all
  calibrated against level-threshold onsets. A denser, cleaner onset supply moves every one of them,
  and X3 is the standing warning: three times the onsets pushed discrimination *through* the gate
  because the gained onsets were micro-gaps rather than line starts.
- **Whether it must be optional.** A second detector that disagrees with the first needs a rule for
  which wins, and "whichever says yes" is not that rule.

! Do **not** open this by re-running a threshold sweep. The measurement that would justify it is a
VAD-derived onset list scored against `check-vs-embedded` ground truth on the titles V9 and V10
failed on — if it cannot beat them there, nothing downstream matters.

## `IDEA-ACQUIRE` — download a subtitle, sync it, and keep it only if it verifies

> **Implemented → `agentic/plans/IDEA-ACQUIRE-(DONE).md`.** Shipped in 1.6.0.0. That file carries
> the verified 10.11 API contract, the design, the settled decisions and the pre-implementation
> checks — `AQ-P6` since answered and closed. Read it before adding to this entry.

For an item with no subtitle in a wanted language, ask Jellyfin's own `ISubtitleManager` for the
provider's result list and work down it: download one, sync it, and let the audio check decide. A
verdict that verifies → the file stays as a sidecar. Anything else → the file is removed and the
next candidate is tried, until one verifies or the list is exhausted. Every attempt is recorded
against the provider's ID for that subtitle so a later run never spends quota on a candidate this
one already rejected. **Only subtitles that both synced and verified are left in the library.**

! **This reverses a decision recorded as permanent.** `RM-SCOPE` in the plan states the plugin
never contacts a provider, and the Phase 10 spec is withdrawn on the same grounds; `QuotaLimiter`
was deleted rather than left as dead code. Opening this means amending both, in the plan, as a
deliberate reversal — ¬adding a phase beside them and leaving the contradiction for a reader to
find.

**What is new since that withdrawal** is the acceptance test. Phase 10 was refused partly ∵ *a bad
match is worse than no subtitle* and nothing could tell them apart at write time. The audio check
now can, on the titles it can measure — that is exactly the question it answers, against the video's
own audio, independently of the engine. The idea is therefore ¬"be a downloader"; it is **use the
check the plugin already has as the gate on someone else's downloader**, and that is the only part
worth building.

What was unshaped, kept for why the built system is shaped the way it is. ! **Every point below is
resolved in the plan** — incl. *two downloaders race*, which `AQ-P6` disproved outright. ¬read the
list as open work.

- ! **`Inconclusive` is ¬a rejection, and treating it as one deletes every candidate.** The check
  refuses a sizeable, well-characterised slice of the library at any threshold by either method —
  the whole basis of `IDEA-VAD`. On those titles the loop either accepts blind or exhausts the list
  and leaves the item worse off *and* poorer. A three-way verdict needs a third behaviour, and
  "keep the first one" is the honest candidate ∵ it matches what the user gets today.
  ! **Built** — `RequireConclusiveDownloads`, off. The third behaviour is the setting, and the
  engine-score floor is what still stands under it. → `ARCHITECTURE.md`, *the abstention*.
- ! **A successful sync is ¬evidence of a correct match.** Z1: `ffsubsync` picks its rate from a
  fixed list of standard ratios, so every output lands on one — including output from a different
  show's subtitle. The engine's own score is worse still (Z3, refused twice). Only the check's
  verdict can carry this, which makes the point above load-bearing rather than an edge case.
- **The loop multiplies quota spend by design.** Today one item costs one download; this costs up
  to N, and the failures are pure loss. OpenSubtitles limits per account per day → a first sweep
  over a library of any size exhausts an allowance and then keeps failing for a reason the user
  cannot see. Needs a per-run and per-day cap, both persisted, and a dry run reporting intended
  downloads without performing them — the dry-run invariant is a **media-filesystem** lock and
  spending an allowance while it is on breaks the promise without writing a byte.
- **The ledger has no home in the current store.** `SyncRecord` is keyed by `(ItemId, TargetKey)`
  and `TargetKey` derives from a sidecar's path — a rejected download leaves no path to key on. The
  attempt log is keyed by provider subtitle ID and must outlive the file, which is a new store
  shape, ¬a field. Then: does *clear database* drop it? Doing so silently re-buys every rejected
  candidate. Does a rejection expire, given a provider can re-upload a fixed version under a new ID?
- **Deleting what it downloaded is a fourth destructive path.** Three exist (`Overwrite`,
  `Remove`, `RollbackService`) and each pays vault → gate → delete → restorable record. A rejected
  download is the one case where vaulting is arguably pointless — the user never had the file — but
  provenance `Downloaded` is already specced as *rollback deletes, not regenerable without spending
  quota again*, and a deletion nothing can undo needs that decided, ¬assumed.
- **Two downloaders still race.** The withdrawal's original objection is untouched by any of the
  above: if Jellyfin's own *Download missing subtitles* task or Bazarr is enabled, both fill the
  same gap, and this one now also *deletes* what the other just fetched → a loop where each run
  re-buys what the last run rejected. This needs a real "something else manages subtitles" story
  before anything is built.

The three features that used to be in this file — OCR of image-based subtitles, SDH stripping, and
subtitle downloading — have been rolled into the design document as
[*Roadmap: the staged pipeline*](../JellyfinPlugin-AutoSubSync%20plan.md), with specs, cross-cutting
design, and numbered implementation steps as Phases 8–10, and have since been built. They outgrew a scratch list: they share a
data model, a queue, and a rollback contract, and specifying them apart from the plan produced
three incompatible answers to the same questions.

**Before adding an entry here, check whether it belongs in the plan instead.** This file is for
something genuinely unshaped. Once a feature has a data model or touches an existing component, it
is a plan section, not an idea — keeping it here means the plan silently stops describing the
system.

## `IDEA-SECTIONS` — find the cuts inside an episode and mend them, only where two methods agree

> **Shaped → `agentic/plans/IDEA-SECTIONS.md`.** That file carries the findings, the decisions
> (`SE-D1`–`SE-D6`), the tiered trigger, the cost arithmetic and the pre-implementation checks. Read it
> before adding to this entry. ! It is ¬to be built before `IDEA-ASR`: it has no speech source of
> its own (`SE-D2`).

The audio check fits one global shift and compares the halves of the runtime, so a subtitle that is
right for most of an episode but jumps at a cut or an edit passes it. The idea: measure every line
against the speech, find the sections, size each section from the audio, and move a section only
when the speech and the audio agree on it. Keep the mended copy only when a re-measure finds one
section and the audio check is at least as good as the original and better on at least one measure.
A mend that fails that test is thrown away, and the subtitle is replaced by download instead.

## `IDEA-SCOPE` — per library: all, none, or only the titles the user picks

> **Shaped → `agentic/plans/IDEA-SCOPE.md`.** That file carries what the code establishes
> (`SC-F1`–`SC-F5`), the decisions (`SC-D1`–`SC-D3`), the storage shape and the pre-implementation
> checks. Read it before adding to this entry.

Scope is one tick per library today. The idea: each library is set to *all*, *none* or *select*, and
select processes only the series and movies the user chose. Whether a title added later joins a
select library automatically is a setting. A choice that goes missing leaves the title alone, ¬the
other way round.

## `IDEA-PEAK` — check one random episode of a season and assume the rest are in sync

> **Shaped → `agentic/plans/IDEA-PEAK.md`.** That file carries what the code establishes
> (`PK-F1`–`PK-F7`), the decisions (`PK-D1`–`PK-D3`), the odds behind one draw and the
> pre-implementation checks. Read it before adding to this entry. ! It is ¬to be built before
> `PK-P1` measures how uniform real seasons are: the whole premise rests on that.

A full scan checks every episode. The idea: with Peak enabled, check one random episode per season,
and where it is in sync, skip the rest of that season. Anything else and the season is processed as
today. One episode with other work pending rules Peak out for its whole season, and an assumed episode
is never reported as a measured one.

## Conventions

- **Cite by stable ID, never by position.** `RM-SCOPE`, `IDEA-SOMETHING`, `B21` — not "idea 4" or
  "the third bullet". Positional references go wrong the moment anything is inserted or reordered,
  and nothing detects it. See `AGENT-HANDOFF.md`.
- A retired entry keeps its ID rather than renumbering the rest.

## Retired

- **`IDEA-EXTRACT`** — auto-extract embedded subtitles to sidecars. v1 already does this, so the
  entry had no content beyond what shipped.
- **`CC-DUPLICATES`** — a claim that plugin outputs would accumulate per video. Wrong: the plugin
  produces at most one file per (video, language, flags), and OCR/download/stripping compete for
  that one slot rather than adding to it. The real and much narrower version — Jellyfin listing
  both the container's embedded track and the sidecar — is a known v1 limitation documented in
  `README.md`, not a roadmap concern.
