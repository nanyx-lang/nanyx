// The check that every diagram on the docs site draws: each block fenced ```mermaid on a page under src/content (see
// `diagrams.mjs`), drawn by the Mermaid the site loads, in headless Chromium, as a reader's browser draws it. A diagram
// that doesn't parse, or doesn't draw, is listed by its page and the line of its fence. It needs no build of the site.
// From `docs/`, with the site's dependencies installed:
//
//   node site/diagrams-test.mjs
//
// It needs Playwright and its Chromium (`npm install --no-save playwright` and `npx playwright install chromium`, where
// they aren't installed already). It exits with 1 when a diagram doesn't draw.

import { readdirSync, readFileSync, statSync } from "node:fs";
import { createServer } from "node:http";
import { createRequire } from "node:module";
import { dirname, join, normalize, relative, sep } from "node:path";
import { fileURLToPath } from "node:url";
import { mermaidConfig } from "./diagram-config.mjs";
import { diagramsIn } from "./diagrams.mjs";

const docs = dirname(dirname(fileURLToPath(import.meta.url)));
const content = join(docs, "src", "content");
const require = createRequire(join(docs, "package.json"));
const { chromium } = require("playwright");
const mermaidDist = dirname(require.resolve("mermaid/dist/mermaid.esm.min.mjs"));

/** @param {string} directory @returns {string[]} */
function pagesIn(directory) {
  return readdirSync(directory)
    .sort()
    .flatMap((name) => {
      const path = join(directory, name);
      return statSync(path).isDirectory() ? pagesIn(path) : name.endsWith(".md") ? [path] : [];
    });
}

const diagrams = pagesIn(content).flatMap((path) =>
  diagramsIn(readFileSync(path, "utf8")).map((diagram) => ({ page: relative(docs, path).split(sep).join("/"), ...diagram })),
);

// Mermaid's build, served as the site serves its chunks, since a page can't import a module from a file.
const server = createServer((request, response) => {
  const pathname = decodeURIComponent(new URL(request.url ?? "/", "http://localhost").pathname);
  const file = normalize(join(mermaidDist, pathname));
  if (pathname === "/") {
    response.writeHead(200, { "content-type": "text/html; charset=utf-8" }).end("<!doctype html><html><body></body></html>");
  } else if (file.startsWith(mermaidDist + sep) && file.endsWith(".mjs")) {
    response.writeHead(200, { "content-type": "text/javascript" }).end(readFileSync(file));
  } else {
    response.writeHead(404).end();
  }
});
await new Promise((resolve) => server.listen(0, "127.0.0.1", () => resolve(undefined)));
const address = server.address();
const origin = `http://127.0.0.1:${typeof address === "object" && address ? address.port : 0}`;

const browser = await chromium.launch();
let failed = 0;
try {
  const page = await browser.newPage();
  await page.goto(origin + "/");
  const results = await page.evaluate(async ([sources, config]) => {
    // @ts-ignore: a module the server above serves.
    const { default: mermaid } = await import("/mermaid.esm.min.mjs");
    mermaid.initialize({ ...config, theme: "base" });
    /** @type {(string | null)[]} */
    const errors = [];
    for (const [index, source] of sources.entries()) {
      try {
        const { svg } = await mermaid.render(`diagram-${index}`, source);
        errors.push(svg.includes("<svg") ? null : "it drew no SVG");
      } catch (error) {
        document.getElementById(`ddiagram-${index}`)?.remove();
        errors.push(String(error instanceof Error ? error.message : error));
      }
    }
    return errors;
  }, [diagrams.map((diagram) => diagram.source), mermaidConfig]);
  for (const [index, error] of results.entries()) {
    if (error === null) continue;
    failed++;
    const { page, line } = diagrams[index];
    console.error(`${page}:${line}: the diagram doesn't draw: ${error}`);
  }
} finally {
  await browser.close();
  server.close();
}

if (diagrams.length === 0) {
  console.error("No page has a diagram: is src/content where the pages are?");
  process.exit(1);
}
console.log(`${diagrams.length - failed} of ${diagrams.length} diagrams drew.`);
process.exit(failed > 0 ? 1 : 0);
