# IDEA-ASR — transcribe the audio where downloading has not produced a subtitle — **SHAPED, ¬BUILT**

Entry: `agentic/IDEAS.md`, `IDEA-ASR`. This file is the shaped version and supersedes it once work
starts. ¬to be implemented before *Pre-implementation checks* pass.

> Key: `→` leads to / therefore · `∵` because · `¬` not · `!` trap, do not violate · `w/` with.

## The question

`IDEA-ACQUIRE` shipped the gap-filling loop: for a language the item has nothing in, ask the
installed providers, sync each candidate, keep only what the video's own audio confirms. It has one
terminal state it cannot improve on — **the providers have nothing, or nothing that verifies**, and
the item is left with no subtitle at all.

Speech recognition is the only remaining source. Read the audio, emit cues, place the result. The
question is ¬whether that is possible — it demonstrably is — but whether **this** plugin should do
it, given that its central invariant is *nothing unconfirmed by the video's own audio reaches the
library* and a transcript is made **of that same audio**.

## Decided w/ the maintainer, this pass

| # | Decision | Where argued |
|---|---|---|
| `AS-D1` | **Both roles**: ship the transcript as a last-resort subtitle **and** read it as evidence | *Design* |
| `AS-D2` | ! **The oracle is a fallback, ¬a default.** The existing check runs first; the transcript is consulted only where it has already abstained, ∵ a transcription is the most expensive unit of work in the plugin | *The oracle rung*, *Cost* |
| `AS-D3` | **Pinned payload**, per-RID, like `seconv`. ¬delegation, ¬a configurable endpoint | `AS-F1`, `AS-F2` |
| `AS-D4` | **Gate on the model's own quality signals** — ! only partly reachable, see `AS-F4` | *The gate* |
| `AS-D5` | `MaxDownloadsPerItem` becomes a **lifetime total per item** when generation is on, ¬a per-run allowance | *The trigger* |
| `AS-D6` | A setting, **off by default**, that exhausts every candidate the providers will offer before generating instead | *The trigger* |
| `AS-D7` | Whether a generated subtitle **ends** the item is a **setting**, ¬a baked-in behaviour | *After generation* |
| `AS-D8` | **Two models pinned**: `small.en` for English audio, multilingual `small` for everything else — ! the second is pinned **¬measured**, by decision | `AS-F7`, *Language* |

## ! The governing constraint — the audio check cannot judge this output

The third invariant holds ∵ a downloaded file may be another show's, and the audio is an
**independent** witness to that. A transcript is ¬independent: its cue times are derived from the
same audio, so they sit on the speech **by construction** — hallucinated words included, ∵ a
hallucination is emitted *at the timestamp the decoder was working on*.

→ `SyncVerifier` would return `Aligned` on a degenerate transcript with the same confidence it
returns on a good one. This is `Z3` — the engine agreeing with itself — raised and refused twice in
`IDEA-VAD`, arriving here from a third direction.

! **Two consequences, both load-bearing:**

- **The gate must be something else.** *Design → The gate*. There is no version of this feature
  where the audio check is the thing keeping bad output out.
- ! **The existing loop must ¬be reused naively.** An ASR file arriving through `SubtitleAcquirer`
  would be handed to the same `SyncVerifier` call as a download and would **sail through it**,
  making the gate vacuous for the one producer it cannot assess. → whatever runs the generator has
  to be distinguishable from a provider at the gate, ¬merely another entry in a candidate list.

## What the research established — verified, ¬assumed

Every claim below was checked against upstream source, the release API, or an archive downloaded
and listed. Figures quoted from upstream prose are marked **unmeasured here**.

### `AS-F1` — the delegation route is closed

[whisper-subs](https://github.com/GeiserX/whisper-subs) is an actively maintained Jellyfin plugin
generating subtitles w/ whisper.cpp, and [subgen](https://github.com/McCloudS/subgen) does the same
as an external service. Delegating to the former was the first choice and it **does not work**:

- It does ¬implement `MediaBrowser`'s `ISubtitleProvider`. Its `Providers/ISubtitleProvider.cs` is
  its **own** internal seam over transcription backends (`WhisperProvider`,
  `RemoteWhisperProvider`, `VocalSeparationProvider`), ¬Jellyfin's interface.
- It delivers by writing a `.generated.srt` sidecar and refreshing the item.

→ it is invisible to `ISubtitleManager`, therefore invisible to `DownloadProviders` and to the
acquire loop. Two residual readings of "delegate", both rejected:

| Reading | Why rejected |
|---|---|
| Call its REST API | Private, unversioned, admin-elevated surface on another plugin; needs a credential this plugin has no store for and must never acquire |
| Adopt its `.generated.srt` output | Zero coupling, but the plugin no longer controls **when** generation happens → `AS-D5`'s ordering is unreachable, ∵ that ordering requires *this* plugin to act at the moment the budget is spent |

! **Triggering is what the ordering needs**, and only a payload of this plugin's own supplies it.
That is the whole argument for `AS-D3`.

### `AS-F2` — the binaries fit the payload model, w/ three named frictions

Release assets on `ggml-org/whisper.cpp`, read from the API:

| RID | Asset | Size |
|---|---|---|
| `linux-x64` | `whisper-bin-ubuntu-x64.tar.gz` | 9.79 MB |
| `linux-arm64` | `whisper-bin-ubuntu-arm64.tar.gz` | 4.61 MB |
| `win-x64` | `whisper-bin-x64.zip` | 8.57 MB |

→ covers both `requiredRids` and one `optionalRid`. `osx-arm64` has no dedicated asset (the
`xcframework` zip is a library bundle, ¬a CLI) → **osx stays unsupported**, as it already is for
`assy-cli` in practice. License is **MIT**, and the archive carries its own `LICENSE`.

**Friction 1 — the binaries live only on rolling build tags.** `v1.9.3` carries **zero** assets;
`b4938` and `b5127` carry the full set. → the lock would pin `tag: b5127` w/ `upstream.version:
1.9.4` (read off `libwhisper.so.1.9.4` inside the archive). ! That is exactly the split
`CLAUDE.md` already defines — *a tool's `version` is the payload revision, ¬the upstream tool's* —
so the model absorbs it without change. `pin-seconv.ps1`'s `-Check` equivalent cannot compare
semver against a build number and would need a different staleness rule.

**Friction 2 — no prebuilt Linux GPU build exists.** GPU archives are Windows-only
(`whisper-cublas-12.4.0-bin-x64.zip`, 674 MB; `whisper-cublas-11.8.0-bin-x64.zip`, 273 MB;
`whisper-bin-win-cuda-13.4.0-arm64.zip`, 289 MB). → **a pinned payload is CPU-only on the commonest
Jellyfin deployment**, and shipping a 674 MB per-RID asset to buy GPU on Windows alone is not
proportionate. ! Plan for CPU. GPU is ¬a phase-one option.

**Friction 3 — the archives carry far more than the CLI.** Listed from the downloaded artefacts:

- `linux-x64` — `whisper-cli`, `libwhisper.so{,.1,.1.9.4}`, `libggml{,-base,-cpu-*}.so` (twelve
  micro-architecture dispatch libraries), plus `whisper-server`, `whisper-bench`,
  `whisper-vad-speech-segments`, `parakeet-cli`, `libparakeet.so*` and ten `test-*` binaries.
- `win-x64` — the same shape under `Release/` as DLLs (`whisper.dll`, `ggml*.dll`), w/ `whisper-cli.exe`
  at **479 KB**, and **more** extras than Linux: `whisper-talk-llama.exe` → `llama.dll` (2.5 MB),
  and the SDL-based `whisper-stream`/`whisper-command` examples → `SDL2.dll` (2.5 MB), plus
  `whisper-lsp.exe`, `whisper-server.exe` and the same `test-*`/`parakeet` set.

! `whisper-bin-win-cpu-arm64.zip` also exists. `win-arm64` is ¬in this plugin's RID set → noted,
¬planned for.

→ the staged payload **prunes to `whisper-cli` + the `whisper`/`ggml` libraries** and asserts the
rest is gone, the way `build-assy.ps1` asserts no ffmpeg was bundled. ! The `ggml-cpu-*` set is a
runtime dispatch mechanism — **¬prune those**; dropping them silently costs the fast path or fails
to load on the host's own micro-architecture.

! **The shared libraries bear on a security invariant.** *The child process environment is
allowlisted, ¬inherited.* On Linux, `libwhisper.so` and the `ggml` set sit beside the binary → the
payload either relies on an `$ORIGIN` RPATH or needs `LD_LIBRARY_PATH` added to the allowlist for
this runner. Windows resolves DLLs from the executable's own directory and needs nothing. → a
pre-implementation check, ¬an assumption.

### `AS-F3` — windowed transcription is native, and matches the existing sample plan

`whisper-cli` takes `-ot/--offset-t N` (offset in ms) and `-d/--duration N` (ms). → the oracle rung
can transcribe **exactly the windows `SyncVerifier.SampleAsync` already plans**, at the same
coverage the check already pays for, rather than the whole feature. This is what makes `AS-D2`
affordable at all.

Other flags that matter, read from `examples/cli/cli.cpp` and its README:

| Flag | Use here |
|---|---|
| `-m` / `-f` | model path, input audio |
| `-osrt` | emit SubRip directly — no cue formatter to write |
| `-oj` / `-ojf` | JSON, and JSON w/ per-token detail |
| `-l LANG` / `-l auto` / `-dl` | spoken language; `-dl` **exits after detecting**, so language detection is cheap and separable |
| `-tr` | translate — ! **to English and nowhere else** |
| `-t N` / `-p N` | threads / processors, → must be bound by the existing concurrency budget |
| `-np` | suppress everything but results |
| `-nth`, `-lpt`, `-et` | no-speech / log-probability / entropy thresholds — see `AS-F4` |
| `-sns`, `--suppress-regex` | suppress non-speech tokens; a regex token filter |
| `-ng` | disable GPU explicitly |
| `--vad`, `-vm` | silero VAD segmentation — see `AS-F6` |

Input formats are `flac, mp3, ogg, wav`. → the video is decoded by **Jellyfin's own ffmpeg** to
16 kHz mono WAV first, which is machinery `SyncVerifier` and `FfmpegProcess` already own. ! The
downmix lesson from the audio check applies unchanged: the channel fold belongs **inside the filter
graph**, ¬as an output option.

### `AS-F4` — ! the confidence gate is only half reachable

`AS-D4` says gate on the model's own quality signals. Checked against the JSON emitter in
`examples/cli/cli.cpp`, that is **partly** true and the design has to say which half:

- **Emitted.** Per segment: `timestamps.from/to`, `offsets.from/to` (ms), `text`. Per **token**
  under `-ojf`: `text`, `id`, **`p`** (token probability), `t_dtw`, and per-token timestamps.
  Top level: `result.language`, model metadata, `params`.
- ! **Not emitted.** There is **no `no_speech_prob`** and **no `avg_logprob`** anywhere in the JSON
  output. `-nth`, `-lpt` and `-et` are **decoder inputs** — thresholds that make whisper suppress a
  segment or retry at a higher temperature — ¬reported outputs. A gate written against them as if
  they were readable per-file scores would be written against fields that do not exist.

→ **the gate is built from three things, and this must be stated in the design rather than
discovered in implementation**: ① aggregated per-token `p` from `-ojf`; ② a **text-level**
degeneracy detector over the finished cues — repetition loops, near-empty output, a single line
repeated across the file — a sibling of `SdhDetector`, which already proves byte-level subtitle
analysis in this codebase; ③ the decoder thresholds set as **inputs** so whisper suppresses more
aggressively before anything is emitted.

! ② is the load-bearing one. Repetition loops are the classic failure and they are visible in the
text alone, which also means the check survives if the JSON shape ever changes.

### `AS-F5` — the models are pinnable, but they are a different shape to any existing payload

Weights are ggml `.bin` files from `huggingface.co/ggerganov/whisper.cpp`, and upstream publishes a
SHA per model in `models/README.md`:

| Model | Disk |
|---|---|
| `tiny` / `tiny.en` | 75 MiB |
| `base` / `base.en` | 142 MiB |
| `small` / `small.en` | 466 MiB |
| `medium` | 1.5 GiB |
| `large-v3` | 2.9 GiB |
| `large-v3-q5_0` | 1.1 GiB |
| **`large-v3-turbo-q5_0`** | **547 MiB** |

→ Five of these were measured against this library, and **`small.en` is the English default** —
`AS-F7`.

Three things this breaks that the current payload model assumes:

- **A model is RID-independent.** `payload.lock.json` shapes every tool as per-RID `payloads`; one
  `.bin` serves every platform. → either a new top-level section, or a tool entry w/ a single
  synthetic RID. ! ¬hand-edit the lock to express it; the writer script has to.
- **The size is an order of magnitude beyond anything fetched today.** The largest current archive
  is ≈42 MB, and `AS-D8` pins **two** ≈465 MiB models — ≈930 MiB together. → each is fetched **only
  when its language is first needed**, ¬both up front. A 465 MiB first-use download on a NAS,
  through `PayloadFetcher`, w/ no resume, is a different user experience and needs its own progress
  and failure story.
- **A second host.** *The download base URL is compiled in* — it must stay compiled in, rendered
  into `PayloadManifest.g.cs` from the lock exactly as the GitHub URLs are. ! A model **picker** on
  the config page is acceptable only as a choice among **compiled-in** entries; a URL or a path
  field is a download-and-execute primitive and violates *no configuration setting resolves an
  executable path*.

Upstream's own SHAs are **SHA-1**. → `pin-*.ps1` must download and compute **SHA-256** locally, as
`pin-seconv.ps1 -Download` already does, and record `verifiedLocally`.

! **A short download reports success — observed, ¬theorised.** Building the benchmark harness, a
model fetch completed w/out error and left a file **12.5 MB shorter** than upstream's published
size; `whisper-cli` then failed with `failed to initialize whisper context`, which names the model
rather than the transfer. → for a 465 MiB fetch through `PayloadFetcher` the hash check is **the
mechanism that makes the feature work at all**, ¬an integrity nicety, and the failure it prevents
surfaces far from its cause. `asrbench/fetch-whisper.ps1` verifies against upstream's SHA-1 and
refetches; the shipping path must do the same against the compiled-in SHA-256 **before** first use,
and must not cache an unverified payload — ! `PayloadStore` never re-hashes an installed payload.

### `AS-F6` — ! silero is already rejected on this library's own data

whisper.cpp ships `--vad` w/ a silero model (`ggml-silero-v6.2.0.bin`, **864 KB**, from
`huggingface.co/ggml-org/whisper-vad`) and the archives carry a standalone
`whisper-vad-speech-segments` binary. That looks like a cheap way to buy the onset half of the
oracle — **and it is a fight already lost here.**

`IDEA-VAD-(DONE).md`, decision `D2`: silero recovered **0 of 20** on the inconclusive bucket,
answered the recall probe **0 of 6** times, and produced **2 false `Misaligned` on correctly-synced
titles** — the one outcome the constraint forbids. It was dropped, and `webrtcvad` shipped instead.

- The tested build was **silero v5** through ONNX, driven by `vadcheck/vad-onsets.py`; whisper.cpp
  offers **v6.2.0**. A version change is a fact, ¬a licence to re-litigate.
- ! **The failure mode is what matters**, ¬the recovery rate: it broke good titles. A cheaper onset
  source is ¬automatically a welcome one.

→ **the onset half must ¬be the justification for this feature.** The case for ASR rests on the
**words**, which no VAD produces at any price. Stated plainly so a later reader does not revive the
onset argument as if it were new.

### `AS-F7` — `small.en` keeps turbo's accuracy at a third of its CPU — measured

Measured w/ `agentic/tools/asrbench/` against this library, read-only. **29 English-audio titles**:
animation, sitcom, drama, sci-fi, sketch, factual, vintage and feature film; 1940s–2020s; mkv and
mp4; h264 and hevc; aac, ac3, eac3 and dts; 1–8 channels; 8 minutes to 2½ hours. Two 90 s windows
per title at ⅓ and ⅔, decoded to 16 kHz mono through the filter graph, as `AS-F3` plans.

- **Reference** — the title's own English subtitle, sidecar or embedded, **realigned per window**
  over ±120 s on the mean WER across models, ∵ this library's subtitles are the ones that need
  syncing. 12 windows moved ≥20 s.
- **Score** — WER after stripping tags, SDH and speaker labels, and folding numerals to words.
- **Set aside** — 5 windows where the largest model was fluent and still missed by >60%: bad
  references. Windows where a model **looped** stay in, ∵ that is the model failing.

| Model | MiB | Median WER | Mean | p90 | Looped | × realtime ¹ |
|---|---|---|---|---|---|---|
| `tiny.en` | 74 | 20.5% | 29.0% | 64.9% | 9/58 | 20.6× |
| `base.en` | 141 | 16.1% | 23.8% | 56.6% | 6/58 | 13.3× |
| `base` | 141 | 18.4% | 24.5% | 55.7% | 8/58 | 12.8× |
| **`small.en`** | **465** | **12.4%** | **20.3%** | **46.7%** | **5/58** | **4.7×** |
| `large-v3-turbo-q5_0` | 547 | 11.3% | 25.7% | 50.0% | 5/58 | 1.4× |

¹ a laptop-class x64 CPU at 8 threads — ¬the server, see `AS-P4`.

**Behind the gate** — looped output refused, as the plugin would (`AS-P6`), i.e. what would be
written:

| Model | Accepted | Refused | Median WER | Mean | p90 | Accepted at >50% WER |
|---|---|---|---|---|---|---|
| `tiny.en` | 49 | 9 | 18.8% | 21.7% | 38.9% | 2 |
| `base.en` | 52 | 6 | 14.0% | 20.0% | 39.8% | 3 |
| `base` | 50 | 8 | 17.2% | 19.0% | 37.2% | 1 |
| **`small.en`** | **53** | **5** | **11.9%** | **14.6%** | **27.4%** | **0** |
| `large-v3-turbo-q5_0` | 53 | 5 | 10.9% | 14.0% | 31.4% | 0 |

On the 45 windows no model looped on: `small.en` 11.4% / 13.7% / 27.4%, turbo 10.9% / 13.1% / 31.4%.

→ **`small.en` is the default for English audio.** Behind the gate it and turbo are level — turbo
½–1 point ahead at median and mean, `small.en` 4 points ahead at p90, both refusing 5 and writing
nothing badly wrong — so cost decides: **3.4× the throughput** and 82 MiB less to fetch. `tiny.en`,
`base.en` and `base` trail on every accuracy column, and each wrote something badly wrong past the
gate.

- ! **Every size loops, the largest included.** Three shapes observed: one line repeated — turbo,
  34 times, over a 1960s live-action window `small.en` read at 19%: 368% WER, and 6 points of
  turbo's ungated mean on its own — invented text over sparse dialogue, and runs of empty cues. The
  harness's repetition rule caught each. They are `AS-P6`'s fixtures.
- ! **Forcing `-l en` on part-Spanish dialogue produced no text on four of five models** — a loop
  on `tiny.en`, a repeated *speaking in foreign language* tag on the rest, both refused by the
  repetition rule. → the language is read from stream metadata or detected (`-dl`) before
  transcribing, ¬assumed.
- ! **`small.en` is English-only → `AS-D8` pairs it w/ multilingual `small`** for every other
  language: same architecture, same ≈465 MiB, and **¬measured here** — the run was stopped before
  both non-English titles, so neither it nor `-dl` accuracy has a number against this library.
  Measuring them is **¬a blocker, by decision**; `AS-P4` still has to time the pair.
- **Not reached:** 8 of 40 discovered titles — six English-audio films and both non-English titles.
  The film figures rest on two features, one near-wordless; they say little about dialogue-heavy
  film.
- **Reproduce:** `node agentic/tools/asrbench/bench.mjs --report` re-renders every table here from
  the last results file and the cached transcripts, reading no media. Results stay local — they
  name titles.

## Design

### The trigger — the budget becomes a lifetime total

**Today.** `MaxDownloadsPerItem` bounds fetches **within one acquire run** (`SubtitleAcquirer`,
the cap branch ahead of each fetch). Across runs, `SyncOrchestrator.BudgetSpent` counts only the
ledger attempts inside the `RetryDownloadsAfterDays` window, and `Spent` returns **0 outright**
when that setting is 0. → each sweep buys up to N *fresh* candidates, for ever; an item is never
finished w/ downloading.

**With generation on** (`AS-D5`): the same number becomes a **lifetime ledger count per item**.
Spend N ever → stop searching, generate. `AS-D6` adds a setting, **off by default**, that instead
keeps today's behaviour and generates only once a sweep returns **no unledgered candidate**.

- ! **A lifetime cap overrides `RetryDownloadsAfterDays`**, which exists precisely to buy again
  later. That setting stops meaning anything for a capped item → the config page would carry two
  settings that contradict each other, and the page has to say which wins.
- ! **The cap must ¬apply to the generator**, or the fallback is capped out before it is reached.
  The budget therefore has to distinguish producers — the **same requirement** the vacuous-gate
  trap raises. One mechanism, two callers; ¬two mechanisms.
- **"Exhausted" is ¬a state a provider can assert.** The honest reading is *a sweep returned no
  unledgered candidate*, which a later upload silently falsifies. → `AS-D6`'s setting cannot
  promise "every subtitle that will ever exist", and its wording must ¬imply it.
- **The ledger already has the shape.** `SyncRecord.AcquireAttempts` is keyed by provider subtitle
  id and outlives the file. A lifetime count is that list without the time filter — ¬a new store.

### After generation — a setting, ¬a behaviour (`AS-D7`)

! **Placing a generated subtitle closes the language gap** → discovery stops emitting an acquire
target → downloading for that language stops **permanently**. That is the default outcome of doing
nothing, and it must be a deliberate choice rather than an accident:

| Mode | Behaviour |
|---|---|
| **Terminal** | The gap is closed. No further searching, no further spend, ever. |
| **Provisional** | The file fills the gap now but the target stays acquirable; later sweeps still search on the retry clock, and a download that **verifies** replaces it — vault → gate → remove → restorable record, as every other destructive path pays. |

Provisional is the more useful and the more expensive: it needs discovery to keep offering a target
that already has a file, which is ¬a shape discovery currently has.

### The gate

Per `AS-F4`, and ordered cheapest-first:

1. **Decoder thresholds as inputs** — `-nth`, `-lpt`, `-et` at or tighter than defaults, so
   degenerate segments are suppressed before emission.
2. **Text-level degeneracy check** over the finished cues — repetition loops, a single line
   repeated, near-empty output, cue count wildly inconsistent w/ the audio's measured speech share.
   A sibling of `SdhDetector`.
3. **Aggregated token probability** from `-ojf`.

! **Refusing means discarding, ¬keeping.** This is the one place the pipeline's standing *failure
is biased toward keeping work* rule inverts, ∵ what would be kept is a file the plugin manufactured
and nothing verified. Nothing the gate refuses reaches the library.

### The oracle rung (`AS-D2`)

**`silencedetect` → `webrtcvad` → transcript**, each rung reached only on `Inconclusive`. The two
standing rules of the second rung carry over **unchanged**:

- ! **Only `Inconclusive` consults the next rung.** A `Misaligned` reading ends the check where it
  stands; a looser second opinion must never overturn a refusal.
- ! **Post-sync only.** A pre-sync verdict from a new detector would *skip* files the engine fixes
  today → it could subtract writes rather than only add verdicts.

**What the transcript adds that no detector can: the words.** Comparing a **downloaded** candidate's
text against a transcript is **¬circular** — a provider's human-authored file and a model reading
the audio are genuinely independent sources. It answers the question nothing in the plugin can ask:
*is this subtitle even for this episode?* `CLAUDE.md` names that gap outright — the check refuses a
wrong-title match **by abstention, ¬detection**. Text overlap converts it into detection.

! **This is worth the most exactly where the check is worst.** A mix whose inter-line floor defeats
`silencedetect` does not stop dialogue being transcribed, and a text comparison is
timing-independent. It is also precisely the `Inconclusive` population that
`RequireConclusiveDownloads` today either burns a whole budget on or keeps blind.

**Partly measured — `AS-P5`.** Two transcript windows per title, scored by content-word overlap
against **every** title's whole reference, ranked their own title strictly first on **28/29** for
every model. The one miss was the same for all five: a near-wordless window pair that left 3–5
content words and tied its own title w/ another. But the spread is narrow — a transcript shares
90–94% of its content words w/ its own reference and **42–45%** w/ an unrelated one, and turbo's
closest wrong pair reached 0.65. → the comparison **abstains below a content-word floor**, and
compares the candidate's cues **over the transcribed time range**, ¬a whole-title bag. ! The form
the rung actually takes — one candidate against one transcript, accept or refuse — still has no
measured threshold.

### Language

The model transcribes the language that is **spoken**. `-tr` translates **to English and nowhere
else**. → *generate Dutch subtitles for an English film* is **not deliverable**, and the setting
must say so rather than appear to offer it. `-dl` gives cheap detection, and the item's audio
stream metadata is the better first guess.

! **The measured default, `small.en`, is English-only** (`AS-F7`). → `AS-D8`: multilingual `small`
carries every other language, chosen from the item's audio stream metadata or `-dl` **before**
transcription. Forcing `-l en` onto other speech is ¬a fallback: it yields a loop or a repeated
tag, ¬text.

### Naming, provenance, rollback

- The plugin **created** the file → it carries `MarkerSuffix`, like every other created output.
- `SubtitleProvenance` gains a value (`Transcribed`). Rollback **deletes** — but unlike a download
  it is **regenerable without spending anyone's quota**, which is a materially different promise
  and the reason it is ¬simply `Created`.
- ! If the adoption route is ever revisited, a file **another plugin** wrote may **¬** carry the
  marker. The marker names what *this* plugin created and `RollbackService` deletes on it.

### Dry run

! *Dry run locks every effect observable outside the plugin's own record store.* Generation is a
media write → locked. The **payload and model fetch** is a network request → locked. Reporting is
*would generate*, which — unlike *would download* — **is** knowable, ∵ it depends on nothing a
third party has to answer.

### The status panel

! *The UI may lag. It may never lie*, and *`Retired` is the only split permitted across the panel*.
→ a generated subtitle must land in the **existing** categories rather than adding a new axis, and
it must ¬be counted as a sync. Where exactly is an open question, ¬a detail: it is the panel
invariant, and getting it wrong is how `FAILED` came to disagree w/ *failed*.

### Settings

Five, before anything is built, on a page that already carries the acquire feature's own: enable
generation · lifetime-vs-exhaust-first (`AS-D6`, off) · terminal-vs-provisional (`AS-D7`) ·
language behaviour · model choice among compiled-in entries — ! `AS-D8` already picks the model from
the audio's language, so the fifth is an **option**, ¬a requirement, and a picker offers
**compiled-in entries only**.

! **Every one of these is an ask, ¬a fix.** *Ask before adding, removing or restyling anything on
the config page* — describe what the user would see and wait.

## Cost

**Measured on a laptop-class x64 CPU at 8 threads** (`AS-F7`) — ! ¬on a NAS, which is `AS-P4`:
`tiny.en` 20.6× realtime, `base.en` 13.3×, `small.en` **4.7×**, `large-v3-turbo-q5_0` **1.4×**.
Upstream's prose — ≈6× for `small`, ≈1× for `large-v3` — is the same order.

- A 45-minute episode costs ≈10 minutes of that CPU on `small.en` and ≈32 on turbo. A NAS-class CPU
  w/ fewer, slower cores plausibly puts turbo **below realtime** — the throughput gap, ¬accuracy, is
  why `small.en` is the default.
- Multilingual `small` (`AS-D8`) is the same architecture at the same size → its cost is **assumed**
  to sit in `small.en`'s order. ! Assumed, ¬measured.
- **Generation** transcribes the **whole** feature. **The oracle rung** transcribes only the planned
  windows (`AS-F3`) — 4–16 × 90 s, i.e. 6–24 minutes of audio — and only on titles that already
  failed to measure **twice**. Those are different costs by an order of magnitude and must be
  costed separately.
- Against `MaxConcurrentSyncs` and `AdaptiveConcurrency` this is the dominant unit of work in the
  plugin by a wide margin — an `ffsubsync` run is seconds to minutes. ! Whatever schedules it must
  bound `-t`/`-p` against the same budget, or one transcription starves the sweep.

## Pre-implementation checks — before any code is written

| # | Check | Why it blocks |
|---|---|---|
| `AS-P1` | Run `whisper-cli` from a **pruned, staged** payload on Linux w/ a cleared environment. Confirm it resolves `libwhisper.so`/`libggml*.so` — `$ORIGIN` RPATH, or `LD_LIBRARY_PATH` must join the allowlist | `AS-F2`. A runner that only works w/ an inherited environment breaks a security invariant |
| `AS-P2` | Confirm which binaries can be pruned without breaking `whisper-cli`. ! Keep every `ggml-cpu-*` | `AS-F2`. Pruning the dispatch set costs the fast path or fails to load |
| `AS-P3` | Capture real `-ojf` output on a real title and confirm the field set — that `p` is present and that `no_speech_prob`/`avg_logprob` are **absent**, as the source says | `AS-F4`. The gate is designed around this |
| `AS-P4` | Measure throughput on the field library, per model, on the server's own CPU — ¬on the dev machine | *Cost*. `small.en` is measured on a dev machine (`AS-F7`); the server's figures are not, and multilingual `small` (`AS-D8`) has none at all |
| `AS-P5` | Feed a **known-wrong** subtitle (another episode's) and a correct one to the **one-to-one**, time-ranged comparison, and fix its threshold and content-word floor | *The oracle rung*. The whole-title ranking is measured — 28/29 — but the accept/refuse threshold the rung needs is not |
| `AS-P6` | Confirm the plugin's text-level detector catches the three loop shapes `AS-F7` reproduced — a repeated line, invented text, empty cues — as fixtures | *The gate*. The harness's rule caught them; the shipped detector is different code and has not seen them |
| `AS-P7` | Decide the model-in-the-lock shape — **two** RID-independent artefacts (`AS-D8`), fetched per language on first need — and confirm `check-payload.ps1` can verify them | `AS-F5`. A RID-independent artefact has no home in the current schema, and ≈930 MiB of them has no fetch story |
| `AS-P8` | Confirm the generated-vs-provider distinction at the gate, in code, before the loop is touched | *The governing constraint*. This is what stops the gate going vacuous |

## Implementation checklist — ¬to be started before the checks above pass

1. Lock + pin script for `whisper-cli` (`tag`, `upstream.version`, per-RID assets, pruning asserts)
   and for both models — `small.en` and multilingual `small` (`AS-D8`), in `AS-F5`'s shape.
   Regenerate `PayloadManifest.g.cs` — **never hand-edit**.
2. `WhisperRuntime` + `WhisperRunner` on the existing `PayloadRuntime` seam, w/ an **allowlisted**
   environment and a linked timeout w/ `Kill(entireProcessTree: true)`, as all three existing spawn
   sites do.
3. Audio preparation through Jellyfin's ffmpeg to 16 kHz mono WAV — filter-graph downmix.
4. The gate, as three layers (`AS-F4`), refusing by **discarding**.
5. The trigger: lifetime budget (`AS-D5`), the exhaust-first setting (`AS-D6`), producer-aware cap.
6. Placement: marker, `Transcribed` provenance, rollback deletes.
7. `AS-D7`'s terminal/provisional setting, and whatever discovery needs to keep offering a
   provisional target.
8. The oracle rung, third after `webrtcvad`, post-sync, `Inconclusive`-only.
9. Harness — `asrcheck/`, driving the gate and the text comparison against fixtures w/out a payload,
   the way `acquirecheck/` drives the download feature w/out a network.
10. Status panel, `README.md` line per setting, `ARCHITECTURE.md` section. ! `verify.ps1` before any
    commit, and the config-page ask before any of it reaches the screen.

## Honest limits

- **The audio check cannot validate this output, and nothing else fully can either.** The gate
  bounds degeneracy; it does not confirm correctness. A fluent, confident, **wrong** transcript
  passes every layer.
- **The onset half of the oracle is not a justification** (`AS-F6`). Silero already failed here and
  broke good titles doing it.
- **CPU-only on Linux** (`AS-F2`), on the deployment that matters most.
- **The words claim is half measured** (`AS-P5`). A transcript ranks its own title first on this
  library, but the one-to-one threshold the rung needs is unmeasured, and near-wordless audio gives
  the comparison nothing to work with.
- **Half the model choice is unmeasured** (`AS-D8`, `AS-F7`). `small.en` is measured against this
  library; multilingual `small` is pinned on its sibling's evidence and a shared architecture, ¬on a
  measurement, and `-dl` accuracy has no number here either. Both figures are dev-machine ones —
  the server's belong to `AS-P4`.
- **This is a scope change, again.** `RM-SCOPE` was reversed once already for `IDEA-ACQUIRE`; the
  line that replaced it — *nothing unconfirmed by the video's own audio is written* — is the line
  this feature cannot satisfy. Building it means amending that line **deliberately and in writing**,
  ¬leaving the contradiction for a later reader to find.

## Rejected alternatives

| Option | Why |
|---|---|
| Delegate to whisper-subs as a provider | `AS-F1` — it is not one, and cannot be reached by the acquire loop |
| Call whisper-subs' REST API | `AS-F1` — private unversioned surface, needs a credential this plugin must not hold |
| Adopt whisper-subs' output | `AS-F1` — no triggering → `AS-D5`'s ordering unreachable |
| A configurable ASR endpoint URL | Violates *the download base URL is compiled in* and *no configuration setting resolves an executable path* |
| Ship a GPU payload | `AS-F2` — Windows-only, 273–674 MB per RID, disproportionate |
| Justify the feature on VAD onsets | `AS-F6` — silero is `[R]` on this library's data, w/ false breaks |
| Let `SyncVerifier` gate the generated file | *The governing constraint* — circular, and vacuous by construction |
