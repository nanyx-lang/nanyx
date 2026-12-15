// Parses the repository's Nanyx with the grammar: every .nyx and .nyxp file git knows and every ```nanyx block of the docs, as the
// compiler's parser corpus does (compiler/Nanyx.Parser.Corpus). A piece that the grammar reads with an error fails the
// run, unless known-failures.txt lists its file with as many failures as it has or more.

import { execFileSync, spawnSync } from 'node:child_process';
import { mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

const grammar = join(dirname(fileURLToPath(import.meta.url)), '..');
const root = join(grammar, '..');
const git = (...args) => execFileSync('git', args, { cwd: root, encoding: 'utf8' }).split('\n').filter(Boolean);

/** Each piece: the file it is from, and its text. */
const pieces = [];
for (const file of git('ls-files', '*.nyx', '*.nyxp')) {
  pieces.push({ source: file, text: readFileSync(join(root, file), 'utf8') });
}
for (const page of git('ls-files', 'docs/src/content/*.md')) {
  const text = readFileSync(join(root, page), 'utf8');
  for (const block of text.matchAll(/^```nanyx([^\n]*)\n([\s\S]*?)^```/gm)) {
    if (!/\bskip\b/.test(block[1])) pieces.push({ source: page, text: block[2] });
  }
}

const scratch = mkdtempSync(join(tmpdir(), 'nanyx-corpus-'));
const paths = pieces.map((piece, index) => {
  const path = join(scratch, `${index}.nyx`);
  writeFileSync(path, piece.text);
  return path;
});

const cli = join(grammar, 'node_modules', '.bin', 'tree-sitter');
const run = spawnSync(cli, ['parse', '--quiet', ...paths], { cwd: grammar, encoding: 'utf8', maxBuffer: 1 << 28 });
rmSync(scratch, { recursive: true });
if (run.error) throw run.error;

/** How many of each file's pieces failed. */
const failures = new Map();
for (const line of run.stdout.split('\n')) {
  const match = /(\d+)\.nyx\s.*\((ERROR|MISSING)/.exec(line);
  if (!match) continue;
  const source = pieces[Number(match[1])].source;
  failures.set(source, (failures.get(source) ?? 0) + 1);
}

/** The failures known and allowed, by file: lines of `<path> <count>`, with `#` comments. */
const known = new Map(
  readFileSync(join(grammar, 'test', 'known-failures.txt'), 'utf8')
    .split('\n')
    .map((line) => line.replace(/#.*/, '').trim())
    .filter(Boolean)
    .map((line) => {
      const [path, count] = line.split(/\s+/);
      return [path, Number(count)];
    }),
);

let failed = false;
for (const [source, count] of [...failures].sort()) {
  const allowed = known.get(source) ?? 0;
  if (count > allowed) {
    failed = true;
    console.error(`${source}: ${count} piece(s) parse with an error, and known-failures.txt allows ${allowed}`);
  }
}
for (const [source, allowed] of known) {
  const count = failures.get(source) ?? 0;
  if (count < allowed)
    console.log(`${source}: known-failures.txt allows ${allowed}, but only ${count} fail now: lower it`);
}

const total = [...failures.values()].reduce((a, b) => a + b, 0);
console.log(`${pieces.length - total} of ${pieces.length} pieces parse with no error.`);
if (failed) process.exit(1);
