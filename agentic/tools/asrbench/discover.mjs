// Resolves one episode or film per curated folder into titles.local.json, with the format facts
// the report breaks results down by. Reads the share sequentially - it is slow and remote.
//
//   node agentic/tools/asrbench/discover.mjs
//
// Input  shows.local.json  - curated {id, kind, era, path, season?, pick?}
// Output titles.local.json - what bench.mjs consumes. Both are machine-local, neither is committed.

import { execFileSync } from 'node:child_process';
import { existsSync, readdirSync, readFileSync, statSync, writeFileSync } from 'node:fs';
import { dirname, extname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const here = dirname(fileURLToPath(import.meta.url));
const ffprobe = join(resolve(here, '..'), 'ffmpeg', 'ffprobe.exe');

const VIDEO = new Set(['.mkv', '.mp4', '.avi', '.m4v', '.mov', '.ts', '.wmv', '.mpg', '.divx']);
const TEXT_SUB = new Set(['subrip', 'ass', 'ssa', 'mov_text', 'webvtt', 'text']);

function probe(file) {
    const out = execFileSync(ffprobe, ['-v', 'error',
        '-show_entries', 'format=format_name,duration,size',
        '-show_entries', 'stream=index,codec_type,codec_name,channels,height,sample_rate',
        '-show_entries', 'stream_tags=language,title',
        '-of', 'json', file], { encoding: 'utf8', maxBuffer: 8 << 20 });
    return JSON.parse(out);
}

function listDir(dir) {
    return readdirSync(dir, { withFileTypes: true });
}

// Two levels at most: the show folder, then one season folder. No recursion over the share.
function findVideo(root, seasonHint, pick) {
    let dir = root;

    if (seasonHint) {
        dir = join(root, seasonHint);
        if (!existsSync(dir)) return null;
    }

    let entries = listDir(dir);
    let videos = entries.filter((e) => e.isFile() && VIDEO.has(extname(e.name).toLowerCase()));

    if (videos.length === 0) {
        const subs = entries.filter((e) => e.isDirectory()
            && !/^(extra|behind|featurette|sample|specials?)/i.test(e.name));
        if (subs.length === 0) return null;

        const seasonish = subs.find((e) => /season|series|s\d/i.test(e.name)) || subs[0];
        dir = join(dir, seasonish.name);
        entries = listDir(dir);
        videos = entries.filter((e) => e.isFile() && VIDEO.has(extname(e.name).toLowerCase()));
        if (videos.length === 0) return null;
    }

    videos.sort((a, b) => a.name.localeCompare(b.name));
    const chosen = videos[Math.min(pick ?? 0, videos.length - 1)];
    return { dir, file: join(dir, chosen.name), name: chosen.name, entries };
}

// Prefer a plain English sidecar over an SDH one - fewer bracketed sound cues to strip.
function findSidecar(found) {
    const base = found.name.slice(0, found.name.length - extname(found.name).length);
    const cands = found.entries
        .filter((e) => e.isFile() && e.name.toLowerCase().endsWith('.srt')
            && e.name.startsWith(base))
        .map((e) => e.name);

    if (cands.length === 0) return null;

    const score = (n) => {
        const l = n.toLowerCase();
        let s = 0;
        if (/\.(en|eng|english)\b/.test(l)) s -= 4;
        if (/sdh|hi\b|forced/.test(l)) s += 2;
        return s;
    };

    cands.sort((a, b) => score(a) - score(b) || a.length - b.length);
    return join(found.dir, cands[0]);
}

function main() {
    const showsPath = join(here, 'shows.local.json');
    if (!existsSync(showsPath)) {
        console.error(`missing ${showsPath}`);
        process.exit(1);
    }

    const shows = JSON.parse(readFileSync(showsPath, 'utf8'));
    const out = [];
    let skipped = 0;

    for (const show of shows) {
        process.stdout.write(`${show.id.padEnd(26)}`);

        if (!existsSync(show.path)) {
            console.log('MISS folder');
            skipped++;
            continue;
        }

        let found;
        try {
            found = findVideo(show.path, show.season, show.pick);
        } catch (e) {
            console.log(`ERR  ${e.message.slice(0, 60)}`);
            skipped++;
            continue;
        }

        if (!found) {
            console.log('MISS no video');
            skipped++;
            continue;
        }

        let meta;
        try {
            meta = probe(found.file);
        } catch (e) {
            console.log(`ERR  probe ${e.message.slice(0, 50)}`);
            skipped++;
            continue;
        }

        const streams = meta.streams || [];
        const audio = streams.find((s) => s.codec_type === 'audio');
        const video = streams.find((s) => s.codec_type === 'video');
        const textSubs = streams.filter((s) => s.codec_type === 'subtitle'
            && TEXT_SUB.has(s.codec_name));

        const engSub = textSubs.find((s) => {
            const l = (s.tags?.language || '').toLowerCase();
            return l.startsWith('en') || l === '';
        });

        const sidecar = findSidecar(found);

        if (!sidecar && !engSub) {
            console.log('SKIP no text reference');
            skipped++;
            continue;
        }

        const durationMin = Math.round(Number(meta.format?.duration || 0) / 60);

        out.push({
            id: show.id,
            kind: show.kind,
            era: show.era,
            audioLang: show.audioLang || 'en',
            note: show.note || null,
            video: found.file.replace(/\\/g, '/'),
            reference: sidecar ? sidecar.replace(/\\/g, '/') : null,
            format: {
                container: (meta.format?.format_name || '').split(',')[0],
                ext: extname(found.name).toLowerCase().slice(1),
                sizeMb: Math.round(Number(meta.format?.size || 0) / 1048576),
                durationMin,
                videoCodec: video?.codec_name || null,
                height: video?.height || null,
                audioCodec: audio?.codec_name || null,
                channels: audio?.channels || null,
                sampleRate: audio?.sample_rate ? Number(audio.sample_rate) : null,
                referenceKind: sidecar ? 'sidecar' : `embedded:${engSub.codec_name}`
            }
        });

        const f = out[out.length - 1].format;
        console.log(`ok   ${String(f.durationMin).padStart(3)}min `
            + `${(f.ext + '/' + f.videoCodec).padEnd(12)} `
            + `${(f.audioCodec + ' ' + f.channels + 'ch').padEnd(11)} `
            + `${String(f.height).padStart(4)}p  ${f.referenceKind}`);
    }

    writeFileSync(join(here, 'titles.local.json'), JSON.stringify(out, null, 2));
    console.log(`\nresolved ${out.length}, skipped ${skipped}`);

    const tally = (key) => {
        const t = {};
        for (const o of out) {
            const v = key.split('.').reduce((a, k) => a?.[k], o);
            t[v] = (t[v] || 0) + 1;
        }
        return Object.entries(t).map(([k, v]) => `${k}:${v}`).join('  ');
    };

    console.log(`kind       ${tally('kind')}`);
    console.log(`era        ${tally('era')}`);
    console.log(`container  ${tally('format.ext')}`);
    console.log(`vcodec     ${tally('format.videoCodec')}`);
    console.log(`acodec     ${tally('format.audioCodec')}`);
    console.log(`channels   ${tally('format.channels')}`);
    console.log(`height     ${tally('format.height')}`);
    console.log(`reference  ${tally('format.referenceKind')}`);
}

main();
