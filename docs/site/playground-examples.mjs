// The playground's examples, and the links that open an example in the playground. The examples menu is every runnable
// example in the language tour, grouped by its page; the links go under every runnable example on every page of the
// docs. An example is runnable when its block is fenced ```nanyx with nothing after it (not a fragment, nor skipped) and
// it doesn't show an error: these are the blocks `RunDocExampleTests.fs` compiles and runs. The playground runs one
// only if it needs no other host than the playground's (`needsAnotherHost`).
// Plain JS so that both astro.config.mjs and the playground page can import it. What a runnable example is, and the
// code it runs as, are in `playground-code.mjs`, which the docs' pages read in the browser too.

import { existsSync, readdirSync, readFileSync, statSync } from "node:fs";
import { dirname, join, relative } from "node:path";
import { fileURLToPath } from "node:url";
import { deflateRawSync } from "node:zlib";
import { visit } from "unist-util-visit";
import { exampleGroups, examplePackages, exampleWorkspaces } from "./examples.mjs";
import { isRunnable, playgroundCode, readsInput, runsCode } from "./playground-code.mjs";

/**
 * @typedef {{ path: string; text: string }} ProgramFile
 * @typedef {{ id: string; title: string; files: ProgramFile[]; readOnly?: string }} PlaygroundExample
 * @typedef {{ page: string; title: string; examples: PlaygroundExample[] }} PlaygroundExampleGroup
 */

/** The name a program of one file has, as the playground page names it (`src/lib/playground/files.ts`). */
const scriptName = "main.nyx";

/**
 * The fragment of a share link to `code`: `code=` and the code, compressed with raw deflate and written in base64url.
 * The playground page decodes it with `DecompressionStream("deflate-raw")`.
 *
 * @param {string} code
 */
export function shareFragment(code) {
  return "code=" + deflateRawSync(Buffer.from(code, "utf8"), { level: 9 }).toString("base64url");
}

/**
 * The fragment of a share link to a program's `files`: `shareFragment` for a program of one file, `main.nyx`, and
 * otherwise `files=` and a JSON array of `[path, text]` pairs, compressed and written as `shareFragment` writes code, as
 * the playground page's Share writes them (`src/lib/playground/share.ts`).
 *
 * @param {ProgramFile[]} files
 */
export function filesFragment(files) {
  if (files.length === 1 && files[0].path === scriptName) return shareFragment(files[0].text);
  const json = JSON.stringify(files.map((file) => [file.path, file.text]));
  return "files=" + deflateRawSync(Buffer.from(json, "utf8"), { level: 9 }).toString("base64url");
}

/** A program of one file, `main.nyx`, whose text is `code`. */
const script = (/** @type {string} */ code) => [{ path: scriptName, text: code }];

/** The link that opens `code`, a docs example, in the playground. */
export function playgroundLink(/** @type {string} */ code) {
  return "/playground#" + shareFragment(playgroundCode(code));
}

/**
 * The repository, the first directory above this file, or above the directory the build runs in, with the console
 * host's package: the build bundles this file into the site's own chunks, which are elsewhere.
 */
export const repository = (() => {
  for (let directory of [dirname(fileURLToPath(import.meta.url)), process.cwd()]) {
    for (;;) {
      if (existsSync(join(directory, "packages", "nanyx.cli.host"))) return directory;
      if (dirname(directory) === directory) break;
      directory = dirname(directory);
    }
  }
  throw new Error("The repository's packages/nanyx.cli.host wasn't found above the docs site.");
})();

/** The repository's `examples` directory, found from the repository as the page's build runs it (see `repository`). */
const examplesDirectory = join(repository, "examples");

/** The source file of a module named as a prelude names it: `nanyx.fs/filesystem` or `nanyx/async`. */
function moduleFile(/** @type {string} */ module) {
  const [owner, name] = module.split("/");
  return owner === "nanyx" ? join(repository, "stdlib", "nanyx", `${name}.nyx`) : join(repository, "packages", owner, "src", `${name}.nyx`);
}

/**
 * What a host's prelude brings into every program: `export <module> (<names>)` lines, as a map from each name to the
 * module it comes from.
 *
 * @param {string} file
 */
function preludeNames(file) {
  /** @type {Map<string, string>} */
  const names = new Map();
  for (const match of readFileSync(file, "utf8").matchAll(/^export ([\w./]+) \(([^)]*)\)/gm)) {
    for (const name of match[2].split(",")) names.set(name.trim(), match[1]);
  }
  return names;
}

/**
 * The names the context `name` that `module` exports brings into scope with it: its members, each of its lines
 * `  member: type`, and the defs attached to it, `export def Name.x`, which are in scope by their bare names wherever
 * the context is, as `start` and `await` are with `Async`. A type that isn't a context, such as `Path`, brings in none:
 * what is attached to it is reached through it, `Path.of`.
 */
function contextMembers(/** @type {string} */ module, /** @type {string} */ name) {
  const file = moduleFile(module);
  if (!existsSync(file)) return [];
  const lines = readFileSync(file, "utf8").replace(/\r\n/g, "\n").split("\n");
  const start = lines.findIndex((line) => new RegExp(`^export context ${name}\\b`).test(line));
  if (start < 0) return [];
  const attached = lines.flatMap((line) => {
    const def = new RegExp(`^export def ${name}\\.(\\w+)`).exec(line);
    return def ? [def[1]] : [];
  });
  // Its members are on the lines after one that opens them, `export context Env = (`, up to the `)` that closes them.
  const members = [];
  for (let index = start + 1; lines[start].endsWith("(") && index < lines.length && !lines[index].startsWith(")"); index++) {
    const member = /^  (\w+)\s*:/.exec(lines[index]);
    if (member) members.push(member[1]);
  }
  return [...members, ...attached];
}

/**
 * What only the console host gives a program, and the playground's host doesn't: the names its prelude brings in that
 * the playground's doesn't, with the members of the contexts among them (`args`, `exit`, `readFile`, ...) and the defs
 * attached to them (`start`, `await`), each with the module it comes from; and what an
 * import of the modules they come from names: the module (`nanyx.cli/env`) when the playground's prelude takes
 * something else from its package, else the package (`nanyx.fs`).
 *
 * @type {{ names: Map<string, string>; imports: Set<string> } | null}
 */
let consoleOnly = null;

function consoleOnlyNames() {
  if (consoleOnly) return consoleOnly;
  const console = preludeNames(join(repository, "packages", "nanyx.cli.host", "src", "cli.prelude.nyx"));
  const playground = preludeNames(join(repository, "packages", "nanyx.playground.host", "src", "playground.prelude.nyx"));
  const playgroundPackages = new Set([...playground.values()].map((module) => module.split("/")[0]));
  /** @type {Map<string, string>} */
  const names = new Map();
  const imports = new Set();
  for (const [name, module] of console) {
    if (playground.has(name)) continue;
    names.set(name, module);
    const owner = module.split("/")[0];
    imports.add(playgroundPackages.has(owner) ? module : owner);
    for (const member of contextMembers(module, name)) names.set(member, module);
  }
  consoleOnly = { names, imports };
  return consoleOnly;
}

/**
 * Why the playground can't run a program, or null when it can: it names a host with `::host` (but for
 * `::host nanyx.playground.host`); or depends on a package from the index, `::install nanyx.json 0.2.0`, which the
 * playground can't download; or imports or depends on a module that only the console host can run, such as
 * `nanyx.fs`'s; or uses, outside a comment, a name that only the console host's prelude brings in, such as `args`,
 * `exit` or `FileSystem`, and that it doesn't declare itself. What the console host brings in and the playground's
 * doesn't is read from the two hosts' preludes (`packages/nanyx.cli.host` and `packages/nanyx.playground.host`).
 *
 * @param {string} code
 * @returns {string | null}
 */
export function whyNotInPlayground(code) {
  const { names, imports } = consoleOnlyNames();
  const lines = code.replace(/\r\n/g, "\n").split("\n").map((line) => line.replace(/--.*$/, ""));
  for (const line of lines) {
    const host = /^::host\s+(\S+)/.exec(line);
    if (host && host[1] !== "nanyx.playground.host") return `It runs under the host ${host[1]}, and the playground has only its own.`;
    // A package from the index, which the playground can't download; the packages the compiler ships, it has.
    const dependency = /^::install\s+(\S+)\s+\d/.exec(line);
    if (dependency && !existsSync(join(repository, "packages", dependency[1]))) {
      return `It needs ${dependency[1]}, a package from the index, which the playground can't download.`;
    }
    // An import, a dependency, or a line of an `import (...)` group.
    const imported = /^(::install|import)\s/.test(line) || /^\s+[\w.]+\/[\w/]+(\s|$)/.test(line);
    const module = imported ? [...imports].find((module) => new RegExp(`(^|\\s|\\()${module.replace(/\./g, "\\.")}(\\/|\\s|$)`).test(line)) : undefined;
    if (module) return consoleOnlyReason(module, module);
  }
  // A name the program declares itself, such as its own `type Request`, is its own.
  const declared = new Set(lines.flatMap((line) => [...line.matchAll(/\b(?:type|def|context|pattern)\s+([A-Za-z_]\w*)/g)].map((match) => match[1])));
  for (const line of lines) {
    const name = (line.match(/[A-Za-z_]\w*/g) ?? []).find((word) => names.has(word) && !declared.has(word));
    if (name) return consoleOnlyReason(`\`${name}\``, names.get(name));
  }
  return null;
}

/** Why the playground can't run a program that uses `what`, from `module`, which only the console host provides. */
function consoleOnlyReason(/** @type {string} */ what, /** @type {string} */ module) {
  return module.startsWith("nanyx.fs")
    ? `It works with files (${what}), which the playground can't yet (#2759).`
    : `It uses ${what}, which only the console host provides.`;
}

/**
 * Whether a program needs a host other than the playground's, which the playground can't run, so it gets no playground
 * link (see `whyNotInPlayground`).
 *
 * @param {string} code
 */
export function needsAnotherHost(code) {
  return whyNotInPlayground(code) !== null;
}

/**
 * Whether a ```nanyx block, with `meta` the words after `nanyx` on its fence, opens in the playground: it is runnable
 * (`isRunnable`), is one file (not files that each start `-- file: <name>`), and needs no other host.
 *
 * @param {string} meta
 * @param {string} code
 */
export function opensInPlayground(meta, code) {
  return isRunnable(meta, code) && !code.startsWith("-- file:") && !needsAnotherHost(code);
}

/**
 * The ```nanyx blocks of a markdown page, with their fence's words and the heading above them.
 *
 * @param {string} text
 * @returns {{ meta: string; code: string; heading: string }[]}
 */
function blocksOf(text) {
  const lines = text.replace(/\r\n/g, "\n").split("\n");
  const blocks = [];
  let heading = "";
  for (let index = 0; index < lines.length; index++) {
    const line = lines[index].trim();
    const headingMatch = /^#{1,6}\s+(.*)$/.exec(lines[index]);
    if (headingMatch) heading = headingMatch[1].replace(/`/g, "").trim();
    if (!line.startsWith("```")) continue;
    let close = index + 1;
    while (close < lines.length && !lines[close].trim().startsWith("```")) close++;
    if (line.startsWith("```nanyx")) {
      blocks.push({ meta: line.slice("```nanyx".length), code: lines.slice(index + 1, close).join("\n") + "\n", heading });
    }
    index = close;
  }
  return blocks;
}

/** A frontmatter field of a markdown page. */
function frontmatter(/** @type {string} */ text, /** @type {string} */ field) {
  const match = new RegExp(`^${field}:\\s*"?(.*?)"?\\s*$`, "m").exec(text.split(/^---$/m)[1] ?? "");
  return match ? match[1] : "";
}

/**
 * Every runnable tour example, grouped by its page in the tour's order, each titled by the heading it is under (and
 * numbered when a heading has several), with the code the playground opens. `tour` is the tour's pages, by their
 * paths: the page reads them with `import.meta.glob`.
 *
 * @param {Record<string, string>} tour
 * @returns {PlaygroundExampleGroup[]}
 */
export function tourExampleGroups(tour) {
  const pages = Object.entries(tour)
    .map(([file, text]) => {
      const page = (file.split("/").pop() ?? file).replace(/\.md$/, "");
      return { page, text, title: frontmatter(text, "title"), order: Number(frontmatter(text, "order") || 99) };
    })
    .sort((a, b) => a.order - b.order || a.page.localeCompare(b.page));
  return pages
    .map(({ page, text, title }) => {
      const runnable = blocksOf(text).filter(({ meta, code }) => opensInPlayground(meta, code));
      const counts = new Map();
      for (const { heading } of runnable) counts.set(heading, (counts.get(heading) ?? 0) + 1);
      const seen = new Map();
      const examples = runnable.map(({ code, heading }, index) => {
        const n = (seen.get(heading) ?? 0) + 1;
        seen.set(heading, n);
        const name = heading || title;
        return { id: `${page}-${index + 1}`, title: counts.get(heading) > 1 ? `${name} (${n})` : name, files: script(playgroundCode(code)) };
      });
      return { page, title, examples };
    })
    .filter((group) => group.examples.length > 0);
}

/** A file's text, its line endings made `\n`. */
const textOf = (/** @type {string} */ file) => readFileSync(file, "utf8").replace(/\r\n/g, "\n");

/**
 * The example `id`, `title`, of `files`, with why the playground can't run it, `readOnly`, when it can't (what
 * `whyNotInPlayground` says of any of its source files) or `cannot` says.
 *
 * @param {string} id
 * @param {string} title
 * @param {ProgramFile[]} files
 * @param {string | null} cannot
 * @returns {PlaygroundExample}
 */
function repositoryExample(id, title, files, cannot = null) {
  const readOnly = cannot ?? files.filter((file) => file.path.endsWith(".nyx")).map((file) => whyNotInPlayground(file.text)).find((why) => why !== null) ?? null;
  return readOnly ? { id, title, files, readOnly } : { id, title, files };
}

/**
 * The package in `examples/<directory>` as an example: its manifest and its source files, which the playground builds
 * as a package, under its own host in place of the console's. One whose manifest names another host can't run in the
 * playground, and nor can one that depends on a package from the index, which the playground can't download.
 *
 * @param {{ directory: string; title: string }} example
 */
function packageExample({ directory, title }) {
  const root = join(examplesDirectory, directory);
  const manifest = readdirSync(root).find((name) => name.endsWith(".nyxp"));
  if (!manifest) throw new Error(`examples/${directory} has no manifest.`);
  const manifestText = textOf(join(root, manifest));
  const host = /host\s*=\s*\(\s*package\s*=\s*"([^"]+)"/.exec(manifestText)?.[1];
  const dependency = [...manifestText.matchAll(/\(\s*package\s*=\s*"([^"]+)"\s*,\s*from\s*=\s*#version/g)]
    .map((match) => match[1])
    .find((name) => !existsSync(join(repository, "packages", name)));
  const sources = (/** @type {string} */ folder) =>
    readdirSync(folder, { withFileTypes: true }).flatMap((entry) =>
      entry.isDirectory() ? sources(join(folder, entry.name)) : entry.name.endsWith(".nyx") ? [join(folder, entry.name)] : [],
    );
  const files = [
    { path: manifest, text: manifestText },
    ...sources(join(root, "src"))
      .sort()
      .map((file) => ({ path: relative(root, file).replace(/\\/g, "/"), text: textOf(file) })),
  ];
  const cannot =
    host && host !== "nanyx.cli.host" && host !== "nanyx.playground.host"
      ? `It runs under the host ${host}, and the playground has only its own.`
      : dependency
        ? `It needs ${dependency}, a package from the index, which the playground can't download.`
        : null;
  return repositoryExample(`example-${directory.replace(/\./g, "-")}`, title, files, cannot);
}

/**
 * The examples in the repository's `examples` directory, which aren't the tour's: grouped as the docs' Examples section
 * groups them (`examples.mjs`), and its packages after them, each group titled `Examples: <group>`; its workspaces, which the playground can't run, aren't among them. Each holds its code
 * as it is in the repository, and one the playground can't run holds why, `readOnly`. Every file and package in the
 * directory must be listed in `examples.mjs`, so that none is left out of the menu.
 *
 * @returns {PlaygroundExampleGroup[]}
 */
export function repositoryExampleGroups() {
  const listed = new Set([
    ...exampleGroups.flatMap((group) => group.examples.map((example) => example.file)),
    ...examplePackages.map((p) => p.directory),
    ...exampleWorkspaces.map((w) => w.directory),
  ]);
  const unlisted = readdirSync(examplesDirectory).filter(
    (name) => !listed.has(name) && (name.endsWith(".nyx") || statSync(join(examplesDirectory, name)).isDirectory()),
  );
  if (unlisted.length > 0) throw new Error(`examples/ has ${unlisted.join(", ")}, which docs/site/examples.mjs doesn't list.`);
  const files = exampleGroups.map((group) => ({
    page: `examples-${group.title.toLowerCase().replace(/\W+/g, "-")}`,
    title: `Examples: ${group.title}`,
    examples: group.examples.map((example) =>
      repositoryExample(
        `example-${example.slug}`,
        example.title,
        script(textOf(join(examplesDirectory, example.file))),
        example.skip ? `The compiler gets it wrong in the playground yet (#${example.skip}).` : null,
      ),
    ),
  }));
  return [...files, { page: "examples-packages", title: "Examples: Packages", examples: examplePackages.map(packageExample) }];
}

/** The example the playground starts with when it has nothing else: the tour's hello world, from its `@entry` section. */
export function defaultExample(/** @type {PlaygroundExampleGroup[]} */ groups) {
  for (const group of groups) {
    for (const example of group.examples) {
      if (example.files.length === 1 && /^@entry\s*\ndef main = \{\s*\n\s*println\("Hello, World!"\)/m.test(example.files[0].text)) return example;
    }
  }
  throw new Error("The tour has no hello world for the playground to start with (attributes.md, under @entry).");
}

/**
 * A remark plugin that puts a bar under each example on a docs page that opens in the playground (`opensInPlayground`),
 * `<div data-tour-run>`, which `src/lib/playground/tour.ts` gives a Run button and an output, and whose code it makes
 * editable in place. The error reference's examples get none, as each shows the error of its section, and nor do those
 * in a standard library page's generated reference. An example
 * that only declares things, so that running it would print nothing (`data-no-output`, `runsCode`), or that reads input
 * (`data-reads-input`) gets neither.
 * It holds an "Open in the playground" link, which loads the page afresh (`data-astro-reload`), since a page the client
 * router swaps in isn't cross-origin isolated, and a program in it couldn't read input.
 */
export function remarkPlaygroundLinks() {
  return (/** @type {any} */ tree, /** @type {any} */ file) => {
    const filePath = String(file?.path ?? file?.history?.[0] ?? "").replace(/\\/g, "/");
    if (!filePath.includes("/content/") || filePath.endsWith("/content/standard-tools/errors.md")) return;
    // A standard library page's generated reference, between these comments, holds doc comments' examples, which are
    // checked where they are written, not as the page's.
    /** @type {[number, number][]} */
    const generated = [];
    visit(tree, "html", (/** @type {any} */ node) => {
      const line = node.position?.start.line ?? 0;
      if (node.value.startsWith("<!-- The reference below is generated")) generated.push([line, Infinity]);
      else if (node.value.startsWith("<!-- End of the generated reference.") && generated.length > 0) generated[generated.length - 1][1] = line;
    });
    const inGenerated = (/** @type {any} */ node) =>
      generated.some(([start, end]) => (node.position?.start.line ?? 0) > start && (node.position?.start.line ?? 0) < end);
    /** @type {[any, number][]} */
    const found = [];
    visit(tree, "code", (/** @type {any} */ node, /** @type {number | undefined} */ index, /** @type {any} */ parent) => {
      if (parent && index !== undefined && node.lang === "nanyx" && !inGenerated(node) && opensInPlayground(node.meta ?? "", node.value + "\n")) {
        found.push([parent, index]);
      }
    });
    // From the last, so that inserting a link doesn't move the blocks still to come.
    for (const [parent, index] of found.reverse()) {
      const code = parent.children[index].value + "\n";
      const flag = !runsCode(code) ? " data-no-output" : readsInput(code) ? " data-reads-input" : "";
      parent.children.splice(index + 1, 0, {
        type: "html",
        value:
          `<div class="tour-run" data-tour-run${flag}>` +
          `<a class="tour-run-open" href="${playgroundLink(code)}" data-astro-reload>Open in the playground</a></div>`,
      });
    }
  };
}

/**
 * A rehype plugin that has every link to the playground or to a demo load the page afresh (`data-astro-reload`), not
 * through the client router: a page the router swaps in isn't cross-origin isolated, since the headers come with the
 * page's own response, and a program in it couldn't read input, nor a demo wait for an event; and a demo's page isn't
 * one of the site's.
 */
export function rehypePlaygroundReload() {
  return (/** @type {any} */ tree) => {
    visit(tree, "element", (/** @type {any} */ node) => {
      const href = node.tagName === "a" ? String(node.properties?.href ?? "") : "";
      if (href === "/playground" || href.startsWith("/playground#") || href.startsWith("/demos/")) node.properties.dataAstroReload = "";
    });
  };
}
