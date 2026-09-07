#!/usr/bin/env node
// Is every spawned child actually under the shared deadline?
// ! Reads the C# as text. No harness can construct the runners without spawning a real child,
//   so the invariant is checked where it lives: in the source.

import { readFileSync, readdirSync, statSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { dirname, join, relative, sep } from 'node:path';

const ROOT = join(dirname(fileURLToPath(import.meta.url)), '..', '..');

// The four places a deadline is armed. Each must arm it unconditionally.
const SITES = [
  join('Cli', 'AssyCliRunner.cs'),
  join('Cli', 'SeConvRunner.cs'),
  join('Services', 'SyncVerifier.cs'),
  join('Subtitles', 'FfmpegProcess.cs')
];

// The one file allowed to name the raw setting.
const OWNER = join('Configuration', 'PluginConfiguration.cs');

const SKIP = new Set(['bin', 'obj', 'agentic', '.git']);

function sources(dir, found = []) {
  for (const entry of readdirSync(dir)) {
    if (SKIP.has(entry)) { continue; }

    const full = join(dir, entry);

    if (statSync(full).isDirectory()) { sources(full, found); }
    else if (entry.endsWith('.cs')) { found.push(full); }
  }

  return found;
}

// A line still carrying code once its comment is gone.
function codeLines(text) {
  return text
    .split('\n')
    .map((line, i) => [i + 1, line.replace(/\/\/.*$/, '')])
    .filter(([, line]) => line.trim().length > 0);
}

function main() {
  const failures = [];
  const files = sources(ROOT);

  console.log(`Is every spawned child under the shared deadline?  (${files.length} files)\n`);

  // ! The generalizing half. A new spawn site reading the setting directly fails here without
  //   anyone remembering to add it to SITES.
  const leaked = [];

  for (const file of files) {
    const rel = relative(ROOT, file);
    if (rel === OWNER) { continue; }

    for (const [n, line] of codeLines(readFileSync(file, 'utf8'))) {
      if (line.includes('PerSyncTimeoutMinutes')) {
        leaked.push(`${rel.split(sep).join('/')}:${n}`);
      }
    }
  }

  report('the raw setting is read in one file only', leaked, failures);

  // Each known site arms the deadline, and does it unconditionally.
  const missing = [];
  const conditional = [];

  for (const site of SITES) {
    const text = readFileSync(join(ROOT, site), 'utf8');
    const name = site.split(sep).join('/');

    if (!/\.CancelAfter\(\s*config\.EffectiveSyncTimeout\s*\)/.test(text)) {
      missing.push(name);
      continue;
    }

    // A CancelAfter with an if on either of the two preceding code lines is gated.
    const lines = codeLines(text);
    const at = lines.findIndex(([, l]) => l.includes('CancelAfter(config.EffectiveSyncTimeout)'));

    if (lines.slice(Math.max(0, at - 2), at).some(([, l]) => /\bif\s*\(/.test(l))) {
      conditional.push(`${name}:${lines[at][0]}`);
    }
  }

  report('every spawn site arms the deadline', missing, failures);
  report('no site arms it conditionally', conditional, failures);

  if (failures.length > 0) {
    console.error(`\ncheck-timeout: ${failures.length} check(s) failed`);
    process.exit(1);
  }

  console.log('\ncheck-timeout: the deadline has no off position');
}

function report(label, offenders, failures) {
  const ok = offenders.length === 0;
  if (!ok) { failures.push(label); }

  console.log(
    `  ${ok ? 'ok  ' : 'FAIL'} ${label.padEnd(42)} ` +
    (ok ? 'none' : offenders.join(', ')));
}

main();
