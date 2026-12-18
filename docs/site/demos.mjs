// The demos, browser apps from the repository's `examples` directory that the site serves under `/demos`, each a page of
// its own, cross-origin isolated (`vercel.json`) since the browser host's worker waits with `Atomics.wait`. Vercel, which
// builds the site, has no .NET SDK, so the Compiler workflow builds them, with the compiler it has just tested, into a
// compiler release's `nanyx-demos.zip` asset, a directory for each demo, named as `demos` names it, holding what
// `nanyx build` wrote. The site's build unpacks the asset of the release the playground runs (`playgroundRelease`) into
// `public/demos`, so a demo runs on the same release as the playground; a release without the asset, or without a demo
// in it, has none, and `/demos` lists only the demos there are. To unpack them for `npm run dev`:
//
//   node site/demos.mjs
//
// To try demos you built yourself, set `NANYX_DEMOS_ZIP` to the path of a zip laid out as the asset is. The Compiler
// workflow asks which packages to build with `node site/demos.mjs list`, which prints each demo's name and package.

import { existsSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import { join } from "node:path";
import { pathToFileURL } from "node:url";
import { assetUrl, playgroundRelease, unzip, writeFiles } from "./playground-compiler.mjs";
import { repository } from "./repository.mjs";

/**
 * The demos: each one's name, the last part of its URL, `/demos/<name>`; its package, from the repository's root; its
 * title; and what it shows, for the list on `/demos`.
 */
export const demos = [
  {
    name: "nim",
    package: "examples/nim.page",
    title: "Nim",
    description:
      "Two players take 1, 2 or 3 sticks from a heap, and whoever takes the last one wins. Each player is a strategy, " +
      "Perfect, Random, Cheating or you, and a strategy is a context the game is played in. Check moves catches a cheat.",
  },
  {
    name: "lost-ping",
    package: "examples/lostping",
    title: "Lost Ping",
    description:
      "An endless runner: the robot Ping has lost the connection and runs through a server room to find it, jumping " +
      "tangled cables and ducking dropped packets. Keys, or a tap, play it.",
  },
  {
    name: "stowage",
    package: "examples/stowage",
    title: "Stowage",
    description:
      "A falling-crate puzzle: the crane lowers loads of crates into a ship's hold, and every row they fill is " +
      "shipped out. Slide, turn and drop them with the keys, or the pads on a phone.",
  },
  {
    name: "glowworm",
    package: "examples/glowworm",
    title: "Glowworm",
    description:
      "A worm crawls through a dark cave eating fireflies, a segment longer and a little faster for each one, until it " +
      "runs into the wall or its own tail. The arrows or WASD steer it, and on a phone, a pad of buttons.",
  },
  {
    name: "overdue",
    package: "examples/overdue",
    title: "Overdue",
    description:
      "A walk through a library at closing time, drawn in 3D with CSS: find the eight stray books and bring them back " +
      "to the returns desk before the doors lock. WASD and the arrows walk and turn, and on a phone, a pad to hold.",
  },
  {
    name: "thaw",
    package: "examples/thaw",
    title: "Thaw",
    description:
      "A block breaker: slide a brazier to bounce an ember up into a frozen wall and melt it, block by block, through " +
      "four walls of thicker ice. The arrows or A and D slide it, and on a phone, a pad to hold.",
  },
  {
    name: "unfold",
    package: "examples/unfold",
    title: "Unfold",
    description:
      "A JSON playground: paste or type JSON and see where it goes wrong as you type, fold it as a tree, format, " +
      "minify or sort it, and ask it questions in a small query language, `.books[] | select(.year > 1900) | .title`.",
  },
  {
    name: "reckon",
    package: "examples/reckon",
    title: "Reckon",
    description:
      "A spreadsheet whose cells know their units: 5 km / 25 min is a speed, and 5 km + 25 min an error. A change " +
      "works out again only the cells that read it, and flashes them; cycles are caught, and every change can be undone.",
  },
];

/** Where the demos are unpacked, found from the repository, since `/demos` reads it from the site's bundled chunks. */
const target = join(repository, "docs", "public", "demos");
const marker = join(target, "release.json");

/** The asset a release carries its demos in. */
const asset = "nanyx-demos.zip";

/**
 * `files`, a demos zip's, with each demo's page given a `<base>` of its own directory: a demo's page is served at
 * `/demos/<name>`, with no slash after it, where the scripts beside it, which it names relative to itself, would be
 * looked for in `/demos`.
 *
 * @param {[string, Buffer][]} files
 * @returns {[string, Buffer][]}
 */
export function based(files) {
  return files.map(([path, bytes]) => {
    const [name, file] = path.split("/");
    if (file !== "index.html" || path !== `${name}/${file}`) return [path, bytes];
    const page = bytes.toString("utf8");
    if (!page.includes("<head>")) throw new Error(`${path} has no <head> to give a <base>`);
    return [path, Buffer.from(page.replace("<head>", `<head>\n    <base href="/demos/${name}/">`), "utf8")];
  });
}

/** The demos whose files the build unpacked, in the order `demos` gives them, for `/demos` to list. */
export function unpackedDemos() {
  return demos.filter((demo) => existsSync(join(target, demo.name, "program.json")));
}

/** Unpacks the demos of the release the playground runs, or of `NANYX_DEMOS_ZIP`, into `public/demos`. */
export async function unpackDemos() {
  const local = process.env.NANYX_DEMOS_ZIP;
  if (local) {
    writeFiles(target, based(unzip(readFileSync(local))));
    writeFileSync(marker, JSON.stringify({ release: null, from: local }) + "\n");
    console.log(`The demos are ${local}: ${unpackedDemos().map((demo) => demo.name).join(", ") || "none"}.`);
    return;
  }
  if (playgroundRelease === null) {
    rmSync(target, { recursive: true, force: true });
    console.log("No compiler release is named for the playground (site/playground-compiler.mjs), so there are no demos.");
    return;
  }
  if (existsSync(marker) && JSON.parse(readFileSync(marker, "utf8")).release === playgroundRelease) {
    console.log(`The demos are release ${playgroundRelease}'s, already unpacked.`);
    return;
  }
  const url = assetUrl(playgroundRelease, asset);
  const response = await fetch(url);
  // A release made before the demos were built has no such asset: the site then has no demos.
  if (response.status === 404) {
    rmSync(target, { recursive: true, force: true });
    console.log(`Release ${playgroundRelease} has no ${asset}, so there are no demos.`);
    return;
  }
  if (!response.ok) throw new Error(`${url}: ${response.status} ${response.statusText}`);
  writeFiles(target, based(unzip(Buffer.from(await response.arrayBuffer()))));
  writeFileSync(marker, JSON.stringify({ release: playgroundRelease }) + "\n");
  console.log(`The demos are release ${playgroundRelease}'s, from ${url}: ${unpackedDemos().map((demo) => demo.name).join(", ") || "none"}.`);
}

if (import.meta.url === pathToFileURL(process.argv[1] ?? "").href) {
  if (process.argv[2] === "list") for (const demo of demos) console.log(`${demo.name} ${demo.package}`);
  else await unpackDemos();
}
