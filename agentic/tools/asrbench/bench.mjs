// Ranks whisper ggml models on accuracy against size across a wide title population, and measures
// two things the plan rests on: whether a transcript can tell one title from another (AS-P5) and
// how often a model degenerates into repetition (AS-P6). Reads media read-only.
//
//   node agentic/tools/asrbench/bench.mjs                     # every discovered title
//   node agentic/tools/asrbench/bench.mjs --windows 2
//   node agentic/tools/asrbench/bench.mjs --models tiny.en,base.en
//   node agentic/tools/asrbench/bench.mjs --titles <id>,<id>
//   node agentic/tools/asrbench/bench.mjs --reuse             # keep extracted wavs and transcripts
//   node agentic/tools/asrbench/bench.mjs --report [--from <results.json>]   # re-render, no media

import { spawnSync } from 'node:child_process';
import { existsSync, mkdirSync, readdirSync, readFileSync, writeFileSync } from 'node:fs';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const here = dirname(fileURLToPath(import.meta.url));
const toolsDir = resolve(here, '..');
const ffmpeg = join(toolsDir, 'ffmpeg', 'ffmpeg.exe');
const ffprobe = join(toolsDir, 'ffmpeg', 'ffprobe.exe');

// Cache outside the repo by default. Keep in step with fetch-whisper.ps1.
const cacheRoot = process.env.ASRBENCH_CACHE
    || join(process.env.LOCALAPPDATA || here, 'autosubsync-asrbench');

const whisper = join(cacheRoot, 'bin', 'Release', 'whisper-cli.exe');
const modelDir = join(cacheRoot, 'models');
const workDir = join(cacheRoot, 'work');
const resultDir = join(here, 'results');

const args = process.argv.slice(2);
const flag = (name) => {
    const i = args.indexOf(`--${name}`);
    return i >= 0 && i + 1 < args.length ? args[i + 1] : null;
};
const has = (name) => args.includes(`--${name}`);

const WINDOW_MS = 90_000;
const WINDOW_COUNT = Number(flag('windows') || 2);
const THREADS = flag('threads') || '4';

// How far the reference is allowed to be out before its window is realigned, and at what step.
const REF_SEARCH_MS = 120_000;
const REF_STEP_MS = 10_000;

// Evenly spread, never at the very start or end - titles and credits are not speech.
const WINDOW_FRACTIONS = Array.from(
    { length: WINDOW_COUNT }, (_, i) => (i + 1) / (WINDOW_COUNT + 1)
);

const MULTILINGUAL = (name) => !name.endsWith('.en');

// ---------------------------------------------------------------- subtitles

function parseSrt(text) {
    const cues = [];

    for (const block of text.replace(/\r/g, '').split(/\n\n+/)) {
        const lines = block.split('\n').filter((l) => l.trim() !== '');
        if (lines.length < 2) continue;

        const timeLine = lines.find((l) => l.includes('-->'));
        if (!timeLine) continue;

        const m = timeLine.match(
            /(\d+):(\d+):(\d+)[,.](\d+)\s*-->\s*(\d+):(\d+):(\d+)[,.](\d+)/
        );
        if (!m) continue;

        const toMs = (h, mi, s, ms) =>
            (+h) * 3600000 + (+mi) * 60000 + (+s) * 1000 + (+ms.padEnd(3, '0').slice(0, 3));

        cues.push({
            startMs: toMs(m[1], m[2], m[3], m[4]),
            endMs: toMs(m[5], m[6], m[7], m[8]),
            text: lines.slice(lines.indexOf(timeLine) + 1).join(' ')
        });
    }

    return cues;
}

const ONES = ['zero', 'one', 'two', 'three', 'four', 'five', 'six', 'seven', 'eight', 'nine',
    'ten', 'eleven', 'twelve', 'thirteen', 'fourteen', 'fifteen', 'sixteen', 'seventeen',
    'eighteen', 'nineteen'];
const TENS = ['', '', 'twenty', 'thirty', 'forty', 'fifty', 'sixty', 'seventy', 'eighty', 'ninety'];

// Models disagree on digits versus words. Both sides fold to words so the choice costs nothing.
function numToWords(n) {
    if (n < 20) return ONES[n];
    if (n < 100) return (TENS[Math.floor(n / 10)] + (n % 10 ? ' ' + ONES[n % 10] : '')).trim();
    if (n < 1000) {
        return (ONES[Math.floor(n / 100)] + ' hundred'
            + (n % 100 ? ' ' + numToWords(n % 100) : '')).trim();
    }
    if (n < 10000) {
        return (numToWords(Math.floor(n / 1000)) + ' thousand'
            + (n % 1000 ? ' ' + numToWords(n % 1000) : '')).trim();
    }
    return String(n);
}

function normalize(text) {
    return text
        .replace(/<[^>]*>/g, ' ')
        .replace(/\{[^}]*\}/g, ' ')
        .replace(/\[[^\]]*\]/g, ' ')
        .replace(/\([^)]*\)/g, ' ')
        .replace(/[♪♫♩♬]/g, ' ')
        .replace(/’/g, "'")
        .replace(/^[\s->]*[A-Z][A-Z .'-]{1,24}:/gm, ' ')
        .toLowerCase()
        .replace(/(\d[\d,]*)/g, (_, d) => {
            const n = Number(d.replace(/,/g, ''));
            return Number.isFinite(n) && n < 10000 ? ' ' + numToWords(n) + ' ' : ' ';
        })
        .replace(/[^a-z'\s]/g, ' ')
        .replace(/\s+/g, ' ')
        .trim()
        .split(' ')
        .filter((w) => w !== '' && w !== "'");
}

function wer(ref, hyp) {
    if (ref.length === 0) return hyp.length === 0 ? 0 : 1;

    let prev = new Array(hyp.length + 1);
    let cur = new Array(hyp.length + 1);
    for (let j = 0; j <= hyp.length; j++) prev[j] = j;

    for (let i = 1; i <= ref.length; i++) {
        cur[0] = i;
        for (let j = 1; j <= hyp.length; j++) {
            const cost = ref[i - 1] === hyp[j - 1] ? 0 : 1;
            cur[j] = Math.min(prev[j] + 1, cur[j - 1] + 1, prev[j - 1] + cost);
        }
        [prev, cur] = [cur, prev];
    }

    return prev[hyp.length] / ref.length;
}

const STOP = new Set(['the', 'a', 'an', 'and', 'or', 'but', 'of', 'to', 'in', 'is', 'it', 'you',
    'i', 'that', 'this', 'we', 'he', 'she', 'they', 'for', 'on', 'with', 'as', 'at', 'be', 'are',
    'was', 'have', 'has', 'do', 'not', 'no', 'yes', 'me', 'my', 'your', 'what', 'so', 'if', 'all',
    'just', 'well', 'oh', 'now', 'here', 'there', 'will', 'can', 'get', 'got', 'know', 'like',
    'one', 'out', 'up', 'go', 'him', 'her', 'them', 'his', 'from', 'about', 'would', 'could']);

// Bag-of-words overlap. Order-free and timing-free, which is what the wrong-title test needs.
function overlap(refWords, hypWords) {
    const content = (ws) => new Set(ws.filter((w) => w.length > 3 && !STOP.has(w)));
    const r = content(refWords);
    const h = content(hypWords);
    if (r.size === 0 || h.size === 0) return 0;

    let hit = 0;
    for (const w of h) if (r.has(w)) hit++;
    return hit / h.size;
}

// AS-P6: the classic whisper failure is a line repeating forever. Measure it from the cues alone.
function repetition(cues) {
    if (cues.length < 2) return { repeatRate: 0, longestRun: cues.length ? 1 : 0 };

    let repeats = 0;
    let run = 1;
    let longest = 1;

    for (let i = 1; i < cues.length; i++) {
        const a = cues[i - 1].text.trim().toLowerCase();
        const b = cues[i].text.trim().toLowerCase();
        if (a === b && a.length > 0) {
            repeats++;
            run++;
            longest = Math.max(longest, run);
        } else {
            run = 1;
        }
    }

    return { repeatRate: repeats / (cues.length - 1), longestRun: longest };
}

// ---------------------------------------------------------------- media

function capture(bin, argv, label) {
    const r = spawnSync(bin, argv, { encoding: 'utf8', maxBuffer: 64 << 20 });
    if (r.error) throw new Error(`${label}: ${r.error.message}`);
    if (r.status !== 0) {
        throw new Error(`${label} exit ${r.status}: ${(r.stderr || '').slice(-300)}`);
    }
    return { stdout: r.stdout || '', stderr: r.stderr || '' };
}

function durationMs(video) {
    const { stdout } = capture(ffprobe, ['-v', 'error', '-show_entries', 'format=duration',
        '-of', 'csv=p=0', video], 'ffprobe duration');
    return Math.round(parseFloat(stdout.trim()) * 1000);
}

function subtitleStream(video) {
    const { stdout } = capture(ffprobe, ['-v', 'error', '-select_streams', 's',
        '-show_entries', 'stream=index,codec_name:stream_tags=language', '-of', 'csv=p=0',
        video], 'ffprobe subtitle streams');

    const text = new Set(['subrip', 'ass', 'ssa', 'mov_text', 'webvtt', 'text']);
    for (const line of stdout.trim().split('\n')) {
        const [index, codec, lang] = line.split(',');
        if (!index || !text.has(codec)) continue;
        if (!lang || /^en/i.test(lang)) return Number(index);
    }
    return null;
}

// ! -ss and -t go ahead of -i, and the downmix is inside the filter graph.
function extractWav(video, startMs, outWav) {
    capture(ffmpeg, ['-hide_banner', '-loglevel', 'error', '-y',
        '-ss', (startMs / 1000).toFixed(3), '-t', (WINDOW_MS / 1000).toFixed(3),
        '-i', video, '-vn', '-map', '0:a:0',
        '-af', 'aformat=channel_layouts=mono,aresample=16000',
        '-c:a', 'pcm_s16le', outWav], 'ffmpeg wav');
}

function extractEmbeddedSrt(video, streamIndex, outSrt) {
    capture(ffmpeg, ['-hide_banner', '-loglevel', 'error', '-y',
        '-i', video, '-map', `0:${streamIndex}`, '-c:s', 'srt', outSrt], 'ffmpeg subtitle');
}

function transcribe(modelPath, wav, outPrefix, lang) {
    const started = Date.now();
    capture(whisper, ['-m', modelPath, '-f', wav, '-l', lang, '-osrt', '-of', outPrefix,
        '-np', '-t', THREADS], 'whisper-cli');
    return Date.now() - started;
}

function detectLanguage(modelPath, wav) {
    const r = spawnSync(whisper, ['-m', modelPath, '-f', wav, '-dl', '-np', '-t', THREADS],
        { encoding: 'utf8', maxBuffer: 16 << 20 });
    const blob = `${r.stdout || ''}\n${r.stderr || ''}`;
    const m = blob.match(/auto-detected language:\s*([a-z]{2,3})/i);
    return m ? m[1].toLowerCase() : null;
}

// ---------------------------------------------------------------- run

function main() {
    if (has('report')) {
        reportFromResults();
        return;
    }

    for (const p of [ffmpeg, ffprobe, whisper]) {
        if (!existsSync(p)) {
            console.error(`missing: ${p}\nrun agentic/tools/asrbench/fetch-whisper.ps1 first`);
            process.exit(1);
        }
    }

    const titlesPath = join(here, 'titles.local.json');
    if (!existsSync(titlesPath)) {
        console.error(`missing ${titlesPath} - run discover.mjs first`);
        process.exit(1);
    }

    let titles = JSON.parse(readFileSync(titlesPath, 'utf8'));
    const wanted = flag('titles');
    if (wanted) {
        const keep = new Set(wanted.split(','));
        titles = titles.filter((t) => keep.has(t.id));
    }

    const modelNames = (flag('models')
        || 'tiny.en,base.en,small.en,base,large-v3-turbo-q5_0').split(',');

    const models = modelNames
        .map((name) => ({ name, path: join(modelDir, `ggml-${name}.bin`) }))
        .filter((m) => {
            if (existsSync(m.path)) return true;
            console.warn(`skip ${m.name} - not downloaded`);
            return false;
        });

    for (const m of models) m.sizeMiB = readFileSync(m.path).length / 1048576;

    mkdirSync(workDir, { recursive: true });
    mkdirSync(resultDir, { recursive: true });

    const rows = [];
    const langRows = [];
    const transcripts = {};
    const stamp = new Date().toISOString().replace(/[:.]/g, '-');
    const outPath = join(resultDir, `bench-${stamp}.json`);

    console.log(`${titles.length} titles, ${models.length} models, `
        + `${WINDOW_COUNT} x ${WINDOW_MS / 1000}s windows, ${THREADS} threads\n`);

    let n = 0;
    for (const title of titles) {
        n++;
        const tag = `[${n}/${titles.length}] ${title.id}`;

        if (!existsSync(title.video)) {
            console.log(`${tag} - video unreachable, skipped`);
            continue;
        }

        let dur;
        try {
            dur = durationMs(title.video);
        } catch {
            console.log(`${tag} - probe failed, skipped`);
            continue;
        }

        const windows = WINDOW_FRACTIONS.map((f) => Math.round(dur * f));
        console.log(`${tag}  ${Math.round(dur / 60000)}min  ${title.kind}/${title.era}  `
            + `${title.format?.ext}/${title.format?.audioCodec} ${title.format?.channels}ch`);

        // Non-English audio: the English reference is a translation, so WER is meaningless.
        // Language detection is still worth measuring, and it is cheap.
        if (title.audioLang && title.audioLang !== 'en') {
            const wav = join(workDir, `${title.id}.w0.wav`);
            try {
                if (!existsSync(wav) || !has('reuse')) extractWav(title.video, windows[0], wav);
            } catch {
                console.log('      wav extraction failed, skipped');
                continue;
            }

            for (const model of models.filter((m) => MULTILINGUAL(m.name))) {
                const got = detectLanguage(model.path, wav);
                langRows.push({
                    title: title.id, model: model.name,
                    expected: title.audioLang, detected: got, ok: got === title.audioLang
                });
                console.log(`      ${model.name.padEnd(21)} detected ${got || '?'} `
                    + `(want ${title.audioLang}) ${got === title.audioLang ? 'OK' : 'MISS'}`);
            }
            continue;
        }

        const refSrt = join(workDir, `${title.id}.ref.srt`);
        try {
            if (!existsSync(refSrt) || !has('reuse')) {
                if (title.reference && existsSync(title.reference)) {
                    writeFileSync(refSrt, readFileSync(title.reference, 'utf8'));
                } else {
                    const idx = subtitleStream(title.video);
                    if (idx === null) {
                        console.log('      no text reference, skipped');
                        continue;
                    }
                    extractEmbeddedSrt(title.video, idx, refSrt);
                }
            }
        } catch (e) {
            console.log(`      reference failed: ${e.message.slice(0, 70)}`);
            continue;
        }

        const refCues = parseSrt(readFileSync(refSrt, 'utf8'));
        if (refCues.length < 20) {
            console.log(`      reference has ${refCues.length} cues, skipped`);
            continue;
        }

        for (let w = 0; w < windows.length; w++) {
            const startMs = windows[w];
            const wav = join(workDir, `${title.id}.w${w}.wav`);

            try {
                if (!existsSync(wav) || !has('reuse')) extractWav(title.video, startMs, wav);
            } catch (e) {
                console.log(`      w${w} wav failed: ${e.message.slice(0, 60)}`);
                continue;
            }

            const refWordsAt = (offsetMs) => {
                const from = startMs + offsetMs;
                const inWindow = refCues.filter((c) => {
                    const mid = (c.startMs + c.endMs) / 2;
                    return mid >= from && mid < from + WINDOW_MS;
                });
                return normalize(inWindow.map((c) => c.text).join('\n'));
            };

            if (refWordsAt(0).length < 40 && refWordsAt(REF_SEARCH_MS).length < 40
                && refWordsAt(-REF_SEARCH_MS).length < 40) {
                console.log(`      w${w} too few reference words nearby, skipped`);
                continue;
            }

            const hyps = [];
            for (const model of models) {
                const prefix = join(workDir, `${title.id}.w${w}.${model.name}`);
                const outSrt = `${prefix}.srt`;
                let ms = NaN;

                try {
                    if (!(existsSync(outSrt) && has('reuse'))) {
                        ms = transcribe(model.path, wav, prefix, 'en');
                    }
                } catch (e) {
                    console.log(`      w${w} ${model.name} FAILED: ${e.message.slice(0, 60)}`);
                    continue;
                }

                const hypCues = parseSrt(readFileSync(outSrt, 'utf8'));
                hyps.push({
                    model,
                    ms,
                    cues: hypCues,
                    words: normalize(hypCues.map((c) => c.text).join('\n')),
                    rep: repetition(hypCues)
                });
            }

            if (hyps.length === 0) continue;

            // ! The reference may itself be out of sync - this is a library of subtitles that need
            //   syncing. Scoring a fixed window against a shifted sidecar measures the shift, not
            //   the model. The offset is chosen once per window on the MEAN across models, so no
            //   single model gets an offset fitted to it.
            let bestOffset = 0;
            let bestMean = Infinity;
            for (let off = -REF_SEARCH_MS; off <= REF_SEARCH_MS; off += REF_STEP_MS) {
                const rw = refWordsAt(off);
                if (rw.length < 40) continue;
                const m = mean(hyps.map((h) => wer(rw, h.words)));
                if (m < bestMean) { bestMean = m; bestOffset = off; }
            }

            const refWords = refWordsAt(bestOffset);
            if (refWords.length < 40) {
                console.log(`      w${w} no usable reference at any offset, skipped`);
                continue;
            }

            if (Math.abs(bestOffset) >= 20_000) {
                console.log(`      w${w} ! reference realigned by ${(bestOffset / 1000).toFixed(0)}s`);
            }

            for (const h of hyps) {
                const score = wer(refWords, h.words);
                (transcripts[`${title.id}|${h.model.name}`] ??= []).push(...h.words);

                rows.push({
                    title: title.id,
                    kind: title.kind,
                    era: title.era,
                    format: title.format || null,
                    window: w,
                    model: h.model.name,
                    sizeMiB: Math.round(h.model.sizeMiB),
                    refWords: refWords.length,
                    hypWords: h.words.length,
                    refOffsetMs: bestOffset,
                    wer: score,
                    repeatRate: h.rep.repeatRate,
                    longestRun: h.rep.longestRun,
                    ms: h.ms,
                    xRealtime: Number.isNaN(h.ms) ? null : WINDOW_MS / h.ms
                });

                console.log(`      w${w} ${h.model.name.padEnd(21)} `
                    + `WER ${(score * 100).toFixed(1).padStart(5)}%  `
                    + `rep ${(h.rep.repeatRate * 100).toFixed(0).padStart(3)}%  `
                    + (Number.isNaN(h.ms) ? 'cached' : `${(h.ms / 1000).toFixed(1)}s `
                        + `(${(WINDOW_MS / h.ms).toFixed(1)}x)`));
            }
        }

        transcripts[`${title.id}|REF`] = normalize(refCues.map((c) => c.text).join('\n'));

        // Written per title so a long run that dies still leaves usable data.
        writeFileSync(outPath, JSON.stringify({ rows, langRows }, null, 2));
    }

    report(rows, langRows, transcripts, models, outPath);
}

// Re-renders the report from a finished or interrupted run: rows from its results file, transcripts
// from the cached SRTs. Touches no media and runs no model.
function reportFromResults() {
    const source = flag('from') || latestResult();
    if (!source || !existsSync(source)) {
        console.error('no results file found');
        process.exit(1);
    }

    const data = JSON.parse(readFileSync(source, 'utf8'));
    const rows = data.rows || [];
    const langRows = data.langRows || [];

    const models = [...new Set(rows.map((r) => r.model))].map((name) => ({
        name,
        sizeMiB: rows.find((r) => r.model === name).sizeMiB
    }));

    const transcripts = {};
    for (const id of new Set(rows.map((r) => r.title))) {
        const ref = join(workDir, `${id}.ref.srt`);
        if (existsSync(ref)) {
            transcripts[`${id}|REF`] = normalize(
                parseSrt(readFileSync(ref, 'utf8')).map((c) => c.text).join('\n'));
        }

        const windows = new Set(rows.filter((r) => r.title === id).map((r) => r.window));
        for (const m of models) {
            const words = [];
            for (const w of windows) {
                const srt = join(workDir, `${id}.w${w}.${m.name}.srt`);
                if (existsSync(srt)) {
                    words.push(...normalize(
                        parseSrt(readFileSync(srt, 'utf8')).map((c) => c.text).join('\n')));
                }
            }
            if (words.length) transcripts[`${id}|${m.name}`] = words;
        }
    }

    console.log(`report from ${source} - ${rows.length} rows, no media read`);
    report(rows, langRows, transcripts, models, source.replace(/\.json$/, '-report.json'));
}

function latestResult() {
    if (!existsSync(resultDir)) return null;
    const files = readdirSync(resultDir).filter((f) => /^bench-.*Z\.json$/.test(f)).sort();
    return files.length ? join(resultDir, files[files.length - 1]) : null;
}

const mean = (xs) => (xs.length ? xs.reduce((a, b) => a + b, 0) / xs.length : NaN);
const median = (xs) => {
    if (!xs.length) return NaN;
    const s = [...xs].sort((a, b) => a - b);
    const m = Math.floor(s.length / 2);
    return s.length % 2 ? s[m] : (s[m - 1] + s[m]) / 2;
};
const p90 = (xs) => (xs.length ? [...xs].sort((a, b) => a - b)[Math.floor(xs.length * 0.9)] : NaN);
const pct = (x) => (Number.isNaN(x) ? '-' : (x * 100).toFixed(1) + '%');

function groupTable(rows, models, keyFn, label) {
    const keys = [...new Set(rows.map(keyFn))].sort();
    if (keys.length < 2) return;

    console.log(`\n=== median WER by ${label} ===\n`);
    console.log(`| model | ${keys.join(' | ')} |`);
    console.log(`|---|${keys.map(() => '---').join('|')}|`);

    for (const m of models) {
        const name = m.model ?? m.name;
        const cells = keys.map((k) => {
            const rs = rows.filter((r) => r.model === name && keyFn(r) === k);
            return rs.length ? pct(median(rs.map((r) => r.wer))) : '-';
        });
        console.log(`| ${name} | ${cells.join(' | ')} |`);
    }

    const counts = keys.map((k) => rows.filter((r) => keyFn(r) === k).length / models.length);
    console.log(`| _windows_ | ${counts.map((c) => Math.round(c)).join(' | ')} |`);
}

function report(allRows, langRows, transcripts, models, outPath) {
    if (allRows.length === 0) {
        console.log('\nno rows - nothing measured');
        return;
    }

    // ! A window the largest model fails is one of two things, and they must not be pooled.
    //   Degenerate output is the model failing on the audio - it stays in, it is what AS-P6 is for.
    //   Fluent output that still misses is the reference failing - only that window is set aside.
    const best = [...models].sort((a, b) => b.sizeMiB - a.sizeMiB)[0];
    const degenerate = (r) => r.repeatRate > 0.3 || r.longestRun >= 5;

    const badRef = new Set(allRows
        .filter((r) => r.model === best.name && r.wer > 0.6 && !degenerate(r))
        .map((r) => `${r.title}|w${r.window}`));

    const stuck = new Set(allRows
        .filter((r) => r.model === best.name && r.wer > 0.6 && degenerate(r))
        .map((r) => `${r.title}|w${r.window}`));

    const realignedWindows = new Set(allRows
        .filter((r) => Math.abs(r.refOffsetMs || 0) >= 20_000)
        .map((r) => `${r.title}|w${r.window}`));

    console.log(`\n\nreference windows realigned by >=20s: ${realignedWindows.size}`);
    console.log(`bad-reference windows set aside (${best.name} fluent, WER > 60%): `
        + ([...badRef].join(', ') || 'none'));
    console.log(`model-failure windows kept in (${best.name} degenerate, WER > 60%): `
        + ([...stuck].join(', ') || 'none'));

    const rows = allRows.filter((r) => !badRef.has(`${r.title}|w${r.window}`));
    const titleIds = [...new Set(rows.map((r) => r.title))];
    console.log(`\n\n=== accuracy against size — ${titleIds.length} titles, `
        + `${rows.length} measurements ===\n`);

    const summary = models.map((m) => {
        const rs = rows.filter((r) => r.model === m.name);
        const x = rs.map((r) => r.xRealtime).filter((v) => v != null);
        return {
            model: m.name,
            sizeMiB: Math.round(m.sizeMiB),
            medianWer: median(rs.map((r) => r.wer)),
            meanWer: mean(rs.map((r) => r.wer)),
            p90Wer: p90(rs.map((r) => r.wer)),
            degenerate: rs.filter(degenerate).length,
            xRealtime: mean(x),
            n: rs.length
        };
    }).filter((s) => s.n > 0).sort((a, b) => a.sizeMiB - b.sizeMiB);

    console.log('| model | MiB | median WER | mean WER | p90 WER | degenerate | x realtime | n |');
    console.log('|---|---|---|---|---|---|---|---|');
    for (const s of summary) {
        console.log(`| ${s.model} | ${s.sizeMiB} | ${pct(s.medianWer)} | ${pct(s.meanWer)} `
            + `| ${pct(s.p90Wer)} | ${s.degenerate}/${s.n} | ${s.xRealtime.toFixed(1)}x | ${s.n} |`);
    }

    // AS-P6 as the plugin applies it: degenerate output is refused, not written.
    console.log('\n=== behind the degeneracy gate (AS-P6) ===\n');
    console.log('| model | accepted | refused | median WER | mean WER | p90 WER | accepted at >50% WER |');
    console.log('|---|---|---|---|---|---|---|');

    const windowKey = (r) => `${r.title}|w${r.window}`;

    const gate = summary.map((s) => {
        const rs = rows.filter((r) => r.model === s.model);
        const ok = rs.filter((r) => !degenerate(r));
        const g = {
            model: s.model,
            accepted: ok.length,
            refused: rs.length - ok.length,
            medianWer: median(ok.map((r) => r.wer)),
            meanWer: mean(ok.map((r) => r.wer)),
            p90Wer: p90(ok.map((r) => r.wer)),
            badAccepted: ok.filter((r) => r.wer > 0.5).map(windowKey)
        };
        console.log(`| ${g.model} | ${g.accepted} | ${g.refused} | ${pct(g.medianWer)} `
            + `| ${pct(g.meanWer)} | ${pct(g.p90Wer)} `
            + `| ${g.badAccepted.length}: ${g.badAccepted.join(' ') || '-'} |`);
        return g;
    });

    const allWindows = [...new Set(rows.map(windowKey))];
    const clean = new Set(allWindows.filter((k) => summary.every((s) => {
        const r = rows.find((x) => x.model === s.model && windowKey(x) === k);
        return r && !degenerate(r);
    })));

    console.log(`\n=== same windows for every model - none degenerated on ${clean.size}`
        + `/${allWindows.length} ===\n`);
    console.log('| model | median WER | mean WER | p90 WER |');
    console.log('|---|---|---|---|');
    for (const s of summary) {
        const ws = rows.filter((r) => r.model === s.model && clean.has(windowKey(r)))
            .map((r) => r.wer);
        console.log(`| ${s.model} | ${pct(median(ws))} | ${pct(mean(ws))} | ${pct(p90(ws))} |`);
    }

    groupTable(rows, summary, (r) => r.kind, 'content type');
    groupTable(rows, summary, (r) => r.era, 'era');
    groupTable(rows, summary, (r) => r.format?.ext ?? '?', 'container');
    groupTable(rows, summary, (r) => r.format?.videoCodec ?? '?', 'video codec');
    groupTable(rows, summary, (r) => r.format?.audioCodec ?? '?', 'audio codec');
    groupTable(rows, summary, (r) => `${r.format?.channels ?? '?'}ch`, 'audio channels');
    groupTable(rows, summary, (r) => `${r.format?.height ?? '?'}p`, 'resolution');
    groupTable(rows, summary, (r) => r.format?.referenceKind ?? '?', 'reference kind');
    groupTable(rows, summary, (r) => {
        const d = r.format?.durationMin ?? 0;
        return d < 15 ? 'a <15min' : d < 35 ? 'b 15-35min' : d < 70 ? 'c 35-70min' : 'd >70min';
    }, 'runtime');

    console.log('\n=== worst titles (median WER, smallest and largest model) ===\n');
    const small = summary[0];
    const large = summary[summary.length - 1];
    const perTitle = titleIds.map((id) => ({
        id,
        kind: rows.find((r) => r.title === id)?.kind,
        small: median(rows.filter((r) => r.title === id && r.model === small.model)
            .map((r) => r.wer)),
        large: median(rows.filter((r) => r.title === id && r.model === large.model)
            .map((r) => r.wer))
    })).sort((a, b) => b.large - a.large);

    console.log(`| title | kind | ${small.model} | ${large.model} |`);
    console.log('|---|---|---|---|');
    for (const t of perTitle.slice(0, 12)) {
        console.log(`| ${t.id} | ${t.kind} | ${pct(t.small)} | ${pct(t.large)} |`);
    }

    console.log('\n=== wrong-title separation (AS-P5) ===\n');
    console.log('| model | own title | other titles | separation | own beats every other '
        + '| worst own | best wrong |');
    console.log('|---|---|---|---|---|---|---|');

    const contentWords = (ws) => new Set(ws.filter((w) => w.length > 3 && !STOP.has(w))).size;

    for (const s of summary) {
        const own = [];
        const other = [];
        let ranked = 0;
        let identified = 0;
        const missed = [];

        for (const a of titleIds) {
            const hyp = transcripts[`${a}|${s.model}`];
            if (!hyp) continue;

            let ownV = null;
            let maxOther = -1;
            for (const b of titleIds) {
                const ref = transcripts[`${b}|REF`];
                if (!ref) continue;
                const v = overlap(ref, hyp);
                (a === b ? own : other).push({ v, a, b, n: contentWords(hyp) });
                if (a === b) ownV = v; else maxOther = Math.max(maxOther, v);
            }

            if (ownV === null) continue;
            ranked++;
            if (ownV > maxOther) identified++; else missed.push(`${a}:${ownV.toFixed(2)}<=${maxOther.toFixed(2)}`);
        }

        if (!own.length || !other.length) continue;
        const o = mean(own.map((p) => p.v));
        const x = mean(other.map((p) => p.v));
        const lo = own.reduce((p, q) => (q.v < p.v ? q : p));
        const hi = other.reduce((p, q) => (q.v > p.v ? q : p));
        console.log(`| ${s.model} | ${o.toFixed(3)} | ${x.toFixed(3)} `
            + `| ${(o / Math.max(x, 0.001)).toFixed(2)}x `
            + `| ${identified}/${ranked}${missed.length ? ` miss ${missed.join(' ')}` : ''} `
            + `| ${lo.v.toFixed(3)} ${lo.a} (${lo.n} words) `
            + `| ${hi.v.toFixed(3)} ${hi.a} vs ${hi.b} (${hi.n} words) |`);
    }

    if (langRows.length) {
        console.log('\n=== language detection, non-English audio ===\n');
        console.log('| model | correct | n | misses |');
        console.log('|---|---|---|---|');
        const byModel = [...new Set(langRows.map((r) => r.model))];
        for (const m of byModel) {
            const rs = langRows.filter((r) => r.model === m);
            const miss = rs.filter((r) => !r.ok)
                .map((r) => `${r.title}:${r.detected || '?'}`).join(' ');
            console.log(`| ${m} | ${rs.filter((r) => r.ok).length} | ${rs.length} | ${miss || '-'} |`);
        }
    }

    writeFileSync(outPath, JSON.stringify({
        summary,
        gate,
        badReference: [...badRef],
        modelFailure: [...stuck],
        realignedWindows: [...realignedWindows],
        rows: allRows,
        langRows
    }, null, 2));
    console.log(`\nwrote ${outPath}`);
    console.log('titles are identified by id only - no media paths in the result file');
}

main();
