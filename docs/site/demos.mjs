// The demos, programs for the browser host that the site serves under `/demos` (`src/pages/demos/`): each is a
// package under `docs/demos/`, which the build builds with the compiler release the playground runs
// (`playgroundRelease`), as Vercel, which builds the site, has no .NET SDK to build the compiler. It fetches that
// release's command-line `nanyx` for the platform it builds on, keeps it in `node_modules/.cache` from one build to
// the next, runs `nanyx build` in each demo's directory, and copies what that writes, the module, the runner's
// scripts and the package's static files, into `public/demos/<name>/`. The site's page for a demo starts the
// runner's `nanyx-page.js` from there, cross-origin isolated (`vercel.json`). To build them for `npm run dev`:
//
//   node site/demos.mjs
//
// To build them with a compiler you built yourself, set `NANYX_CLI` to its `nanyx` executable.

import { execFileSync } from "node:child_process";
import { chmodSync, cpSync, existsSync, mkdirSync, readdirSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import { dirname, join, normalize, sep } from "node:path";
import { fileURLToPath, pathToFileURL } from "node:url";
import { gunzipSync } from "node:zlib";
import { playgroundRelease, unzip } from "./playground-compiler.mjs";

const docs = dirname(dirname(fileURLToPath(import.meta.url)));
const demos = join(docs, "demos");
const served = join(docs, "public", "demos");
const cache = join(docs, "node_modules", ".cache", "nanyx-cli");

/** The release asset of the command-line compiler for the platform this runs on, and the name of its executable. */
function platformAsset(release) {
  const arch = { x64: "x64", arm64: "arm64" }[process.arch];
  const os = { linux: "linux", darwin: "osx", win32: "win" }[process.platform];
  if (!arch || !os || (os === "win" && arch !== "x64"))
    throw new Error(`no release of the compiler runs on ${process.platform} ${process.arch}`);
  return os === "win"
    ? { name: `nanyx-${release}-win-x64.zip`, executable: "nanyx.exe" }
    : { name: `nanyx-${release}-${os}-${arch}.tar.gz`, executable: "nanyx" };
}

/**
 * The files in `tar`, an uncompressed tar archive's bytes, as `[path, bytes, mode]`. Only what `tar` writes for a
 * directory of plain files is read: regular files and directories, with GNU long names and ustar prefixes.
 *
 * @param {Buffer} tar
 * @returns {[string, Buffer, number][]}
 */
export function untar(tar) {
  /** @type {[string, Buffer, number][]} */
  const files = [];
  let offset = 0;
  let longName = null;
  const field = (start, length) => tar.toString("utf8", offset + start, offset + start + length).replace(/\0.*$/s, "");
  while (offset + 512 <= tar.length && tar[offset] !== 0) {
    const size = parseInt(field(124, 12).trim() || "0", 8);
    const type = String.fromCharCode(tar[offset + 156] || 48);
    const prefix = field(345, 155);
    const name = longName ?? (prefix ? `${prefix}/${field(0, 100)}` : field(0, 100));
    const data = tar.subarray(offset + 512, offset + 512 + size);
    longName = null;
    if (type === "L") longName = data.toString("utf8").replace(/\0.*$/s, "");
    else if (type === "0" || type === "\0") files.push([name.replace(/^\.\//, ""), Buffer.from(data), parseInt(field(100, 8).trim() || "644", 8)]);
    offset += 512 + Math.ceil(size / 512) * 512;
  }
  return files;
}

/** Writes `files` under `target`, refusing a path that would land outside it. */
function writeFiles(target, files) {
  rmSync(target, { recursive: true, force: true });
  for (const [name, bytes, mode] of files) {
    const path = normalize(join(target, name));
    if (!path.startsWith(target + sep)) throw new Error(`the archive's file ${name} is outside the directory it unpacks to`);
    mkdirSync(dirname(path), { recursive: true });
    writeFileSync(path, bytes);
    if (mode !== undefined) chmodSync(path, mode);
  }
}

/** The `nanyx` executable of the release the playground runs, fetched and unpacked unless it already is. */
async function releasedCompiler(release) {
  const asset = platformAsset(release);
  const target = join(cache, release);
  const executable = join(target, asset.executable);
  if (existsSync(executable)) return executable;
  const url = `https://github.com/nanyx-lang/nanyx/releases/download/compiler%2F${release}/${asset.name}`;
  const response = await fetch(url);
  if (!response.ok) throw new Error(`${url}: ${response.status} ${response.statusText}`);
  const bytes = Buffer.from(await response.arrayBuffer());
  writeFiles(target, asset.name.endsWith(".zip") ? unzip(bytes) : untar(gunzipSync(bytes)));
  console.log(`The demos' compiler is release ${release}, from ${url}.`);
  return executable;
}

/** Builds each demo under `docs/demos/` and puts what it serves in `public/demos/<name>/`. */
export async function buildDemos() {
  const compiler =
    process.env.NANYX_CLI || (playgroundRelease === null ? null : await releasedCompiler(playgroundRelease));
  rmSync(served, { recursive: true, force: true });
  if (compiler === null) {
    console.log("No compiler release is named for the playground (site/playground-compiler.mjs), so there are no demos.");
    return;
  }
  for (const name of readdirSync(demos)) {
    const directory = join(demos, name);
    if (!readdirSync(directory).some((file) => file.endsWith(".nyxp"))) continue;
    execFileSync(compiler, ["build"], { cwd: directory, stdio: "inherit" });
    const out = join(directory, "out");
    const program = JSON.parse(readFileSync(join(out, "program.json"), "utf8"));
    // The site's page for the demo stands in for the runner's own `index.html`.
    cpSync(out, join(served, name), { recursive: true, filter: (path) => path !== join(out, "index.html") });
    console.log(`Built the demo ${name}, ${program.module}, into public/demos/${name}.`);
  }
}

if (import.meta.url === pathToFileURL(process.argv[1] ?? "").href) await buildDemos();
