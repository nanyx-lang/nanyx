// The headless test of the playground page (#2153) and the tour's runnable examples (#2248): it serves the built site as Vercel does, with the playground
// cross-origin isolated (`vercel.json`), opens `/playground` in headless Chromium, and checks that the page loads the
// compiler, runs hello world, gives a program its input, keeps each run's output, shows the official linter's warnings
// for a program that turns it on, runs tasks that take turns where one sleeps, opens a package of several files in
// its tree, edits a second file, runs it, shares it and reopens it, makes a script a package with + File, and opens
// share links and the tour's links without running them; and that every example in its menu that it can run, the tour's runnable ones and
// those in the repository's `examples` directory, and every example that an "Open in the playground" link on another
// page opens, runs under the playground host, and that the menu's others open read-only, saying why; and that a tour page loads the compiler only on an example's first Run, runs an example where it is,
// edits and runs it again, and opens it in the playground as edited; and that an example that only declares things gets
// only its playground link; and that `/demos` lists the demos the build unpacked, each of whose pages runs cross-origin
// isolated, Nim's computer player answers a move, and Lost Ping's, Stowage's and Glowworm's start on a key. From `docs/`, with a compiler built for the browser, and the demos built
// (`site/demos.mjs`) for them to be checked:
//
//   NANYX_BROWSER_ZIP=<nanyx-browser.zip> NANYX_DEMOS_ZIP=<nanyx-demos.zip> npm run build
//   node site/playground-test.mjs
//
// It needs Playwright and its Chromium (`npm install --no-save playwright` and `npx playwright install chromium`, where
// they aren't installed already). It exits with 1 when a check fails.

import assert from "node:assert/strict";
import { existsSync, readdirSync, readFileSync, statSync } from "node:fs";
import { createServer } from "node:http";
import { createRequire } from "node:module";
import { dirname, extname, join, normalize, sep } from "node:path";
import { fileURLToPath } from "node:url";
import { inflateRawSync } from "node:zlib";
import { demos, unpackedDemos } from "./demos.mjs";
import { remarkPlaygroundLinks } from "./playground-examples.mjs";

const docs = dirname(dirname(fileURLToPath(import.meta.url)));
const dist = join(docs, "dist");
const { chromium } = createRequire(join(docs, "package.json"))("playwright");

if (!existsSync(join(dist, "playground", "compiler", "compiler.js"))) {
  console.error("The site in dist/ has no playground compiler: build it with NANYX_BROWSER_ZIP set (see the top of this file).");
  process.exit(1);
}

const types = {
  ".html": "text/html; charset=utf-8",
  ".js": "text/javascript",
  ".mjs": "text/javascript",
  ".css": "text/css",
  ".json": "application/json",
  ".wasm": "application/wasm",
  ".svg": "image/svg+xml",
  ".txt": "text/plain; charset=utf-8",
  ".ttf": "font/ttf",
  ".woff2": "font/woff2",
};

/**
 * Serves `dist` with clean URLs, and the playground's route, the compiler's worker its page starts and the demos, with
 * the headers `vercel.json` gives them.
 */
const server = createServer((request, response) => {
  const pathname = decodeURIComponent(new URL(request.url ?? "/", "http://localhost").pathname);
  const candidates = [pathname, pathname + ".html", join(pathname, "index.html")];
  const file = candidates
    .map((candidate) => normalize(join(dist, candidate)))
    .find((path) => (path === dist || path.startsWith(dist + sep)) && existsSync(path) && statSync(path).isFile());
  if (!file) {
    response.writeHead(404).end();
    return;
  }
  const headers = { "Content-Type": types[extname(file)] ?? "application/octet-stream" };
  if (pathname === "/playground" || pathname.startsWith("/playground/") || pathname.startsWith("/_astro/compile-worker-") || pathname.startsWith("/demos/")) {
    headers["Cross-Origin-Opener-Policy"] = "same-origin";
    headers["Cross-Origin-Embedder-Policy"] = "require-corp";
  }
  response.writeHead(200, headers).end(readFileSync(file));
});
await new Promise((resolve) => server.listen(0, "127.0.0.1", resolve));
const origin = `http://127.0.0.1:${server.address().port}`;

/** A program that echoes each line it reads, until its input ends. */
const echo = `def echo: [Console] () -> () = { _ ->
  match readLine()
    | #some(line) ->
      println("echo: " ++ line)
      echo()
    | _ -> println("end of input")
}

echo()
`;

/** A program whose two tasks take turns where one sleeps, which the playground host provides `Async` for. */
const tasks = `def later: [Async, Clock, Console] string -> () = { text ->
  sleep(100ms)
  println(text)
}

def both = { _ ->
  def first = start! later("the sleeper wakes")
  def second = start! println("another task runs meanwhile")
  await(first)
  await(second)
}

both()
`;

const browser = await chromium.launch();
const context = await browser.newContext();
await context.grantPermissions(["clipboard-read", "clipboard-write"], { origin });
/** What the page fetched of the compiler, to check that a tour page fetches nothing of it until Run. */
const compilerRequests = [];
const errors = [];
/** What the test answers the page's next question for a file's path, `+ File` and Rename asking one. */
let pathAnswer = null;
const watch = (watched) => {
  watched.on("request", (request) => {
    if (new URL(request.url()).pathname.startsWith("/playground/compiler/")) compilerRequests.push(request.url());
  });
  watched.on("pageerror", (error) => errors.push(String(error)));
  // Choosing an example over changed code asks first, as adding a file does; the test says yes, and gives a path.
  watched.on("dialog", (dialog) => (dialog.type() === "prompt" ? dialog.accept(pathAnswer ?? dialog.defaultValue()) : dialog.accept()));
};
let page = await context.newPage();
watch(page);

/** The editor's code, from its lines (`innerText` doubles an empty line). */
const linesOf = (target) => target.locator(".cm-line").allTextContents().then((lines) => lines.join("\n").replace(/\u00a0/g, " ").trimEnd());
const editorText = () => linesOf(page);
/** `text` with `from` replaced by `to`, failing if `text` has no `from`, as when an example it edits is rewritten. */
const edited = (text, from, to) => {
  const result = text.replace(from, to);
  assert.notEqual(result, text, `the text has no ${from} for the test to edit`);
  return result;
};
const outputText = () => page.locator("[data-log]").innerText();
const readyOn = (target) => target.waitForSelector("html[data-playground=ready]", { timeout: 180_000 });
const ready = () => readyOn(page);
/**
 * The toolbar's Run button: `button`, since each run's part of the output pane (`.pg-run`) carries `data-run` too, its
 * number, and a wait on `[data-run]` alone would find a run's output, there as soon as the run starts, and not wait.
 */
const runButton = "button[data-run]";
const idleOn = (target) => target.waitForSelector(`${runButton}:not([hidden]):not([disabled])`, { timeout: 60_000 });
const idle = () => idleOn(page);
/**
 * Clicks Run on `target` and waits for the run it starts to begin, by the part of the output pane each run adds, which
 * stays. Waiting for the button to be hidden instead missed a run quick enough to give it back between two looks, and
 * a page behind the others, whose animation frames are throttled, looks seldom: so the waits poll on a timer (#2554).
 */
const startRunOn = async (target) => {
  const runs = await target.locator(".pg-run").count();
  await target.click(runButton);
  await target.waitForFunction((before) => document.querySelectorAll(".pg-run").length > before, runs, { polling: 100 });
};
const runOn = async (target) => {
  await startRunOn(target);
  await idleOn(target);
};
const run = () => runOn(page);
const setEditorOn = async (target, code) => {
  await target.click(".cm-content");
  await target.keyboard.press("ControlOrMeta+a");
  await target.keyboard.insertText(code);
};
const setEditor = (code) => setEditorOn(page, code);
/**
 * Whether the compiler the page loaded checks code as it is typed and gives its WebAssembly text, which a release before
 * `BrowserCompiler.Check` doesn't, and the page then shows neither: the WebAssembly button is shown only when it does.
 */
const canCheck = async () => (await ready(), page.locator("[data-wat]").isVisible());
/** The code of the tour page's first example that has a Run button: the block before its bar. */
const firstRunnableCode = () =>
  page.locator("[data-tour-run]:has(.tour-run-button)").first().locator("xpath=preceding-sibling::*[1]").locator("xpath=descendant-or-self::pre").first();
/** Runs the editor's code, ending its input whenever it waits for some, until it ends. */
const runToTheEndOn = async (target) => {
  await startRunOn(target);
  const input = target.locator("[data-input-line] input");
  for (;;) {
    await target.waitForFunction(
      () =>
        !document.querySelector("[data-input-line]")?.hidden ||
        (!document.querySelector("button[data-run]")?.hidden && !document.querySelector("button[data-run]")?.disabled),
      null,
      { timeout: 60_000, polling: 100 },
    );
    if (!(await input.isVisible())) break;
    await input.press("Control+d");
  }
  await idleOn(target);
};
const runToTheEnd = () => runToTheEndOn(page);

/** How many playground pages the checks of every example run on at once, each with a compiler of its own (#2554). */
const pagesAtOnce = 4;

/**
 * The problems `each` finds, given a playground page and one of `items`, with `items` split over `pagesAtOnce` pages
 * that each load the playground and go through their share in turn. The pages load one after another: pages that fetch
 * the compiler's `.wasm` at once share one write of it to the browser's cache, which can fail
 * (`ERR_CACHE_WRITE_FAILURE`), and a page whose compiler didn't download never gets ready.
 */
const onPages = async (items, each) => {
  const shares = Array.from({ length: pagesAtOnce }, (_, share) => items.filter((_, index) => index % pagesAtOnce === share));
  const targets = [];
  for (const _ of shares) {
    const target = await context.newPage();
    watch(target);
    await target.goto(`${origin}/playground`);
    await readyOn(target);
    targets.push(target);
  }
  const found = await Promise.all(
    shares.map(async (share, index) => {
      const target = targets[index];
      const problems = [];
      for (const item of share) {
        const problem = await each(target, item);
        if (problem) problems.push(problem);
      }
      await target.close();
      return problems;
    }),
  );
  return found.flat();
};

/**
 * The code each "Open in the playground" link on the built pages outside the tour opens, which the tour's are in the
 * playground's menu: each link's fragment, and its code, decoded as the playground decodes it.
 */
const otherPagesExamples = () => {
  const pages = (/** @type {string} */ directory) =>
    readdirSync(directory, { withFileTypes: true }).flatMap((entry) =>
      entry.isDirectory() ? pages(join(directory, entry.name)) : entry.name.endsWith(".html") ? [join(directory, entry.name)] : [],
    );
  return pages(join(dist, "docs"))
    .filter((file) => !file.startsWith(join(dist, "docs", "tour") + sep))
    .sort()
    .flatMap((file) =>
      [...readFileSync(file, "utf8").matchAll(/class="tour-run-open" href="\/playground#(code=([\w-]+))"/g)].map((link) => ({
        page: file.slice(dist.length + 1),
        fragment: link[1],
        code: inflateRawSync(Buffer.from(link[2], "base64url")).toString("utf8"),
      })),
    );
};
/** What the playground page holds: its examples, by group, and the one it starts with. */
const playgroundData = JSON.parse(readFileSync(join(dist, "playground.html"), "utf8").match(/<script id="playground-data" type="application\/json">(.*?)<\/script>/s)[1]);
const helloWorld = playgroundData.defaultExample.files[0].text;
/** The examples in the menu: the tour's, and those in the repository's `examples` directory. */
const menuExamples = playgroundData.groups.flatMap((group) => group.examples);
/** The files of the menu's example `id`, each `{ path, text }`. */
const exampleFiles = (id) => menuExamples.find((example) => example.id === id).files;
/** The paths of the files the tree lists, in its order, and the one open. */
const treeOf = async (target) => ({
  files: await target.locator("[data-files] .pg-file").evaluateAll((all) => all.map((button) => button.dataset.file)),
  open: await target.locator('[data-files] .pg-file[aria-current="true"]').getAttribute("data-file"),
});
/** Opens the file `path` from the tree, and waits for the editor to show it. */
const openFile = async (target, path) => {
  await target.click(`[data-files] [data-file="${path}"]`);
  await target.waitForSelector(`[data-files] [data-file="${path}"][aria-current="true"]`);
};

const tests = [
  ["the editor takes typing while the compiler loads and compiles its warm-up, in a worker of its own", async () => {
    // A context of its own, so that the code typed, which the page keeps in the browser's storage, isn't what the
    // next page opens with.
    const own = await browser.newContext();
    const loading = await own.newPage();
    watch(loading);
    await loading.goto(`${origin}/playground`);
    await loading.click(".cm-content");
    await loading.keyboard.press("ControlOrMeta+End");
    await loading.keyboard.type("-- typed while loading");
    await loading.waitForFunction(() => document.querySelector(".cm-content")?.textContent?.includes("-- typed while loading"));
    // The text was there before the compiler was ready, which the page says once its first compile has ended.
    assert.notEqual(await loading.evaluate(() => document.documentElement.dataset.playground), "ready");
    await readyOn(loading);
    await own.close();
  }],
  ["the page loads the compiler and starts with the tour's hello world", async () => {
    await page.goto(`${origin}/playground`);
    assert.equal(await page.evaluate(() => crossOriginIsolated), true);
    await ready();
    assert.equal(await editorText(), helloWorld.trimEnd());
    assert.match(await page.locator("[data-release]").innerText(), /Nanyx/);
  }],
  ["Run runs hello world", async () => {
    await run();
    assert.equal((await page.locator(".pg-run").last().innerText()).trim(), "Hello, World!");
  }],
  ["a program reads the lines typed into the input line, and Ctrl+D ends its input", async () => {
    await setEditor(echo);
    await page.click(runButton);
    const input = page.locator("[data-input-line] input");
    await input.waitFor({ state: "visible", timeout: 60_000 });
    await input.fill("hello");
    await input.press("Enter");
    await page.waitForFunction(() => document.querySelector("[data-log]")?.textContent?.includes("echo: hello"));
    await input.waitFor({ state: "visible" });
    await input.press("Control+d");
    await page.waitForFunction(() => document.querySelector("[data-log]")?.textContent?.includes("end of input"));
    await idle();
    assert.equal((await page.locator(".pg-run").last().innerText()).replace(/^Run 2.*\n/, "").trim(), "hello\necho: hello\nend of input");
  }],
  ["each run keeps the output before it, under a divider", async () => {
    assert.equal(await page.locator(".pg-run").count(), 2);
    assert.match(await page.locator(".pg-divider").first().innerText(), /^Run 2/);
    assert.match(await outputText(), /Hello, World![\s\S]*echo: hello/);
  }],
  ["a program that doesn't compile shows its errors, linked to the error reference", async () => {
    await setEditor('println(1 + "a")\n');
    await run();
    const link = page.locator(".pg-run").last().locator(".pg-diagnostic a").first();
    assert.match(await link.getAttribute("href"), /^\/docs\/standard-tools\/errors#nyx\d{4}$/);
  }],
  ["the editor underlines a mistake as it is typed, says what it is, and takes the line away once it is put right", async () => {
    await setEditor('println(1 + "a")\n');
    if (!(await canCheck())) {
      // A compiler released before `Check` checks nothing as the code is typed.
      await page.waitForTimeout(2_000);
      assert.equal(await page.locator(".cm-lintRange-error").count(), 0);
      return;
    }
    const underline = page.locator(".cm-lintRange-error").first();
    await underline.waitFor({ timeout: 60_000 });
    assert.equal(await underline.innerText(), '1 + "a"');
    await underline.hover();
    const tooltip = page.locator(".cm-tooltip-lint");
    await tooltip.waitFor({ timeout: 10_000 });
    assert.match(await tooltip.innerText(), /NYX\d{4}/);
    await setEditor('println(1 + 2)\n');
    await page.waitForFunction(() => !document.querySelector(".cm-lintRange-error"), null, { timeout: 60_000, polling: 100 });
  }],
  ["a program that turns on nanyx.lint shows its diagnostics, as the editor's warnings and before the run's output", async () => {
    await setEditor('::linter nanyx.lint\n\ndef unused = 1\n\nprintln("linted")\n');
    const underline = page.locator(".cm-lintRange-warning").first();
    await underline.waitFor({ timeout: 60_000 });
    assert.equal(await underline.innerText(), "unused");
    await startRunOn(page);
    await page.waitForFunction(() => [...document.querySelectorAll(".pg-run")].at(-1)?.textContent?.includes("linted"), null, { timeout: 60_000, polling: 100 });
    await idle();
    assert.match(await page.locator(".pg-run").last().innerText(), /default\/unusedPrivateDefinitions[\s\S]*linted/);
  }],
  ["WebAssembly shows the WebAssembly text of the code in the output's place, and follows the code as it changes", async () => {
    await setEditor('println("first")\n');
    if (!(await canCheck())) {
      // A compiler released before `Check` gives no WebAssembly text either, so the page has no button for it.
      assert.equal(await page.locator("[data-wat]").isVisible(), false);
      return;
    }
    await page.click("[data-wat]");
    const pane = page.locator("[data-wat-pane]");
    await page.waitForFunction(() => document.querySelector("[data-wat-pane]")?.textContent?.includes("(module"), null, { timeout: 60_000 });
    assert.equal(await page.locator("[data-output]").isVisible(), false);
    assert.match(await pane.innerText(), /first/);
    await setEditor('println("second")\n');
    await page.waitForFunction(() => document.querySelector("[data-wat-pane]")?.textContent?.includes("second"), null, { timeout: 60_000 });
    await setEditor('println(1 + "a")\n');
    await page.waitForFunction(() => document.querySelector("[data-wat-pane]")?.textContent?.includes("doesn't compile"), null, { timeout: 60_000 });
    await page.click("[data-wat]");
    assert.equal(await pane.isVisible(), false);
    assert.equal(await page.locator("[data-output]").isVisible(), true);
  }],
  ["tasks take turns where one sleeps", async () => {
    await setEditor(tasks);
    await runToTheEnd();
    const printed = (await page.locator(".pg-run").last().innerText()).replace(/^Run \d+.*\n/, "").trim();
    assert.equal(printed, "another task runs meanwhile\nthe sleeper wakes");
  }],
  ["Share copies a link that opens the code without running it", async () => {
    await setEditor(echo);
    await page.click("[data-share]");
    await page.waitForFunction(() => document.querySelector("[data-share]")?.dataset.link);
    const link = await page.evaluate(() => navigator.clipboard.readText());
    assert.match(link, /\/playground#code=[\w-]+$/);
    const opened = await context.newPage();
    await opened.goto(link);
    await opened.waitForFunction(() => document.querySelector("[data-log]")?.textContent?.includes("Opened the code from a link"));
    assert.equal(await linesOf(opened), echo.trimEnd());
    assert.equal(await opened.locator(".pg-stdout").count(), 0);
    await opened.close();
  }],
  ["a package of several files opens with its files in the tree, runs, edits a second file and runs again", async () => {
    await page.selectOption("[data-examples]", "example-greeter");
    await idle();
    assert.deepEqual(await treeOf(page), { files: ["greeter.nyxp", "src/greetings.nyx", "src/main.nyx"], open: "src/main.nyx" });
    assert.match(await editorText(), /^module main/);
    await runToTheEnd();
    assert.match(await page.locator(".pg-run").last().innerText(), /Hello, Ada![\s\S]*Goodbye, everyone\./);
    await openFile(page, "src/greetings.nyx");
    const greetings = exampleFiles("example-greeter").find((file) => file.path === "src/greetings.nyx").text;
    await setEditor(edited(greetings, '"Hello, {p.name}!"', '"Hi, {p.name}!"'));
    await runToTheEnd();
    assert.match(await page.locator(".pg-run").last().innerText(), /Hi, Ada![\s\S]*Goodbye, everyone\./);
    // The other files are as they were.
    await openFile(page, "src/main.nyx");
    assert.match(await editorText(), /^module main/);
  }],
  ["Share copies a link to every file of a package, which opens them all", async () => {
    await page.click("[data-share]");
    await page.waitForFunction(() => document.querySelector("[data-share]")?.dataset.link?.includes("#files="));
    const link = await page.evaluate(() => navigator.clipboard.readText());
    assert.match(link, /\/playground#files=[\w-]+$/);
    const opened = await context.newPage();
    watch(opened);
    await opened.goto(link);
    await opened.waitForFunction(() => document.querySelector("[data-log]")?.textContent?.includes("Opened the code from a link"));
    assert.deepEqual((await treeOf(opened)).files, ["greeter.nyxp", "src/greetings.nyx", "src/main.nyx"]);
    await openFile(opened, "src/greetings.nyx");
    assert.match(await linesOf(opened), /"Hi, \{p\.name\}!"/);
    await readyOn(opened);
    await runToTheEndOn(opened);
    assert.match(await opened.locator(".pg-run").last().innerText(), /Hi, Ada!/);
    await opened.close();
  }],
  ["a package's diagnostic names its file, which a click opens, and the tree marks it", async () => {
    await openFile(page, "src/greetings.nyx");
    const greetings = exampleFiles("example-greeter").find((file) => file.path === "src/greetings.nyx").text;
    await setEditor(edited(greetings, '"Hello, {p.name}!"', '"Hello, " ++ 1'));
    await openFile(page, "src/main.nyx");
    await run();
    const link = page.locator(".pg-run").last().locator(".pg-file-link").first();
    assert.equal(await link.innerText(), "src/greetings.nyx");
    await link.click();
    assert.equal((await treeOf(page)).open, "src/greetings.nyx");
    if (await canCheck()) await page.locator('[data-file="src/greetings.nyx"] .pg-file-error').waitFor({ timeout: 60_000 });
  }],
  ["+ File makes a script a package, its statements its @entry, and adds the file, every time", async () => {
    // Six times, each from a script just typed, so that a run that races the conversion, or a check of the script
    // that ends after it, can't pass by luck.
    for (let time = 1; time <= 6; time++) {
      await page.selectOption("[data-examples]", menuExamples.find((example) => example.files.length === 1 && !example.readOnly).id);
      await setEditor(`println("still runs ${time}")\n`);
      pathAnswer = `src/shapes${time}.nyx`;
      await page.click("[data-add-file]");
      pathAnswer = null;
      assert.deepEqual(await treeOf(page), { files: ["playground.nyxp", "src/main.nyx", `src/shapes${time}.nyx`], open: `src/shapes${time}.nyx` });
      assert.match(await editorText(), new RegExp(`^module shapes${time}`));
      await openFile(page, "src/main.nyx");
      assert.match(await editorText(), new RegExp(`^module main\\n\\n@entry\\ndef main = \\{\\n {2}println\\("still runs ${time}"\\)\\n\\}`));
      await run();
      const printed = await page.locator(".pg-run").last().innerText();
      const kept = await page.evaluate(() => localStorage.getItem("nanyx.playground.files"));
      assert.match(printed, new RegExp(`still runs ${time}`), `time ${time}, the output: ${printed}\nthe program, as the page keeps it: ${kept}`);
      assert.equal(await page.locator(".pg-run").last().locator(".pg-diagnostic").count(), 0, printed);
    }
  }],
  ["the Examples section is one page, whose links open every example in examples/ as the menu does", async () => {
    // Its pages, beside which the build writes each one's markdown; the section's root redirects to its page, which a
    // static build may write as an index of its own.
    const pages = readdirSync(join(dist, "docs", "examples")).filter((name) => name.endsWith(".html") && name !== "index.html");
    assert.deepEqual(pages, ["all-examples.html"]);
    const html = readFileSync(join(dist, "docs", "examples", "all-examples.html"), "utf8");
    const linked = [...html.matchAll(/href="\/playground#(code|files)=([\w-]+)"/g)].map(([, kind, data]) => {
      const text = inflateRawSync(Buffer.from(data, "base64url")).toString("utf8");
      return kind === "code" ? [{ path: "main.nyx", text }] : JSON.parse(text).map(([path, text]) => ({ path, text }));
    });
    const repository = playgroundData.groups.filter((group) => group.page.startsWith("examples-")).flatMap((group) => group.examples);
    assert.deepEqual(linked, repository.map((example) => example.files));
    const greeter = page.locator('.prose a[href^="/playground#files="]', { hasText: "Greeter" });
    await page.goto(`${origin}/docs/examples/all-examples`);
    assert.equal(await greeter.getAttribute("data-astro-reload"), "");
    await greeter.click();
    await page.waitForURL(/\/playground$/);
    assert.deepEqual((await treeOf(page)).files, ["greeter.nyxp", "src/greetings.nyx", "src/main.nyx"]);
  }],
  ["a link that doesn't decode opens hello world and says so", async () => {
    // From another page, since going from the playground to it changes only the fragment.
    await page.goto("about:blank");
    await page.goto(`${origin}/playground#code=not-a-link`);
    await page.waitForFunction(() => document.querySelector("[data-log]")?.textContent?.includes("couldn't be read"));
    assert.equal(await editorText(), helloWorld.trimEnd());
    assert.equal(await page.locator("[data-files]").isHidden(), true, "a program of one file has no tree");
  }],
  ["reloading keeps the code last written", async () => {
    await ready();
    await setEditor(echo);
    await page.waitForTimeout(500);
    await page.goto(`${origin}/playground`);
    assert.equal(await editorText(), echo.trimEnd());
  }],
  ["the tour's examples link to the playground, which opens them", async () => {
    await page.goto(`${origin}/docs/tour/attributes`);
    const link = page.locator(".tour-run-open").first();
    assert.equal(await link.getAttribute("data-astro-reload"), "");
    await link.click();
    await page.waitForURL(/\/playground$/);
    assert.equal(await page.evaluate(() => crossOriginIsolated), true);
    assert.equal(await editorText(), helloWorld.trimEnd());
  }],
  ["every example in the menu that the playground can run runs under the playground host", async () => {
    await ready();
    const options = await page.locator("[data-examples] option").evaluateAll((all) => all.map((o) => o.value).filter((v) => v));
    assert.deepEqual(options, menuExamples.map((example) => example.id));
    const runnable = menuExamples.filter((example) => !example.readOnly).map((example) => example.id);
    assert.ok(runnable.length > 100, `the menu has ${runnable.length} examples to run`);
    assert.ok(runnable.includes("example-nim"), "the menu runs the Nim demo's program, examples/Nim.nyx");
    const failed = await onPages(runnable, async (target, id) => {
      await target.selectOption("[data-examples]", id);
      await runToTheEndOn(target);
      const problems = await target.locator(".pg-run").last().locator(".pg-diagnostic, .pg-stderr, .pg-end").allInnerTexts();
      return problems.length > 0 ? `${id}: ${problems.join(" ").trim()}` : undefined;
    });
    assert.deepEqual(failed, []);
  }],
  ["an example the playground can't run opens read-only, saying why in Run's place", async () => {
    const readOnly = menuExamples.filter((example) => example.readOnly);
    assert.ok(readOnly.length > 0, "the menu has examples the playground can't run");
    await page.goto(`${origin}/playground`);
    await ready();
    for (const example of readOnly) {
      await page.selectOption("[data-examples]", example.id);
      assert.equal(await page.locator("[data-read-only]").innerText(), example.readOnly, example.id);
      assert.equal(await page.locator(runButton).isHidden(), true, `${example.id} has no Run`);
      assert.equal(await page.locator(".cm-content").getAttribute("contenteditable"), "false", `${example.id} is read-only`);
      // The editor draws only the lines in view, so a long example's text is the start of its code, of the file open.
      const shown = await editorText();
      assert.ok(shown.length > 0 && example.files.some((file) => file.text.startsWith(shown)), `${example.id} shows its code`);
    }
    // An example it can run gives Run back, and its code can be edited.
    await page.selectOption("[data-examples]", "example-nim");
    await idle();
    assert.equal(await page.locator("[data-read-only]").isHidden(), true);
    assert.equal(await page.locator(".cm-content").getAttribute("contenteditable"), "true");
  }],
  ["every runnable example on every other page opens and runs under the playground host", async () => {
    await page.goto(`${origin}/playground`);
    await ready();
    const examples = otherPagesExamples();
    assert.ok(examples.length > 150, `the pages outside the tour have ${examples.length} runnable examples`);
    const failed = await onPages(examples, async (target, { page: from, fragment, code }) => {
      // As its link opens it, whatever the page had open.
      await target.evaluate((fragment) => (location.hash = fragment), fragment);
      await target.waitForFunction(() => location.hash === "", null, { polling: 100 });
      await runToTheEndOn(target);
      const problems = await target.locator(".pg-run").last().locator(".pg-diagnostic, .pg-stderr, .pg-end").allInnerTexts();
      return problems.length > 0 ? `${from}: ${problems.join(" ").trim()}\n${code}` : undefined;
    });
    assert.deepEqual(failed, []);
  }],
  ["a tour page doesn't load the compiler until an example's Run is pressed", async () => {
    // A page of its own, so that nothing the playground fetched is counted.
    await page.close();
    page = await context.newPage();
    watch(page);
    compilerRequests.length = 0;
    await page.goto(`${origin}/docs/tour/variables`);
    await page.locator(".tour-run-button").first().waitFor();
    await page.waitForTimeout(1000);
    assert.deepEqual(compilerRequests, []);
    assert.equal(await page.evaluate(() => crossOriginIsolated), false);
  }],
  ["a tour example runs where it is", async () => {
    const run = page.locator(".tour-run-button").first();
    await run.click();
    await page.waitForFunction(() => document.querySelector(".tour-run-button")?.textContent === "Run", null, { timeout: 180_000 });
    assert.ok(compilerRequests.length > 0);
    const output = page.locator(".tour-run-output").first();
    assert.equal(await output.isVisible(), true);
    assert.equal(await output.locator(".pg-diagnostic, .pg-stderr, .pg-end").count(), 0);
  }],
  ["a tour example is edited in place, runs as edited, and Reset gives back its code", async () => {
    const code = firstRunnableCode();
    const original = await code.textContent();
    await code.click();
    const editor = page.locator(".tour-run-editor .cm-content").first();
    await editor.waitFor();
    await page.keyboard.press("ControlOrMeta+a");
    await page.keyboard.insertText('println("edited in place")\n');
    await page.locator(".tour-run-button").first().click();
    const output = page.locator(".tour-run-output").first();
    await output.locator(".pg-stdout", { hasText: "edited in place" }).waitFor({ timeout: 60_000 });
    assert.equal(await output.locator(".pg-run").count(), 2);
    const reset = page.locator(".tour-run-reset").first();
    assert.equal(await reset.isVisible(), true);
    await reset.click();
    assert.equal(await linesOf(page.locator(".tour-run-editor").first()), original.trimEnd());
    assert.equal(await reset.isVisible(), false);
  }],
  ["Open in the playground opens an edited example as edited", async () => {
    await page.locator(".tour-run-editor .cm-content").first().click();
    await page.keyboard.press("ControlOrMeta+a");
    await page.keyboard.insertText('println("opened as edited")\n');
    await page.locator("[data-tour-run]:has(.tour-run-button) .tour-run-open").first().click();
    await page.waitForURL(/\/playground$/);
    await ready();
    assert.match(await editorText(), /println\("opened as edited"\)/);
  }],
  ["an example that only declares things gets only the playground link, and isn't editable", async () => {
    const tree = { type: "root", children: [{ type: "code", lang: "nanyx", meta: "", value: "type Point = (x: int, y: int)\n\ndef origin = (x = 0, y = 0)" }] };
    remarkPlaygroundLinks()(tree, { path: "/docs/src/content/tour/example.md" });
    assert.match(tree.children[1].value, /data-no-output/);
    // The piping page's examples only define things.
    await page.goto(`${origin}/docs/tour/piping`);
    const bar = page.locator("[data-tour-run]").first();
    await bar.waitFor();
    assert.equal(await bar.getAttribute("data-no-output"), "");
    assert.equal(await page.locator(".tour-run-button").count(), 0);
    assert.equal(await bar.locator(".tour-run-open").count(), 1);
    await page.locator(".prose pre").first().click();
    await page.waitForTimeout(500);
    assert.equal(await page.locator(".tour-run-editor").count(), 0);
    assert.equal(await page.locator(".tour-run-output").count(), 0);
  }],
  ["an example that needs another host, and the error reference's, get no playground link", async () => {
    for (const value of ["match args()\n  | [name, ..._] -> println(name)\n  | [] -> ()", "::host acme.server ../server\n\nprintln(1)", "::install nanyx.json 0.2.0\n\nprintln(1)"]) {
      const tree = { type: "root", children: [{ type: "code", lang: "nanyx", meta: "", value }] };
      remarkPlaygroundLinks()(tree, { path: "/docs/src/content/language-guide/example.md" });
      assert.equal(tree.children.length, 1, value);
    }
    // A program that declares its own `Request` is its own.
    const own = { type: "root", children: [{ type: "code", lang: "nanyx", meta: "", value: "type Request = (id: int)\n\nprintln(Request(id = 1))" }] };
    remarkPlaygroundLinks()(own, { path: "/docs/src/content/language-guide/example.md" });
    assert.equal(own.children.length, 2);
    assert.doesNotMatch(readFileSync(join(dist, "docs", "standard-tools", "errors.html"), "utf8"), /class="tour-run-open"/);
  }],
  ["/demos lists the demos the build unpacked, and each one's page runs cross-origin isolated", async () => {
    const unpacked = unpackedDemos();
    // Built with NANYX_DEMOS_ZIP, as CI builds it, the site has every demo; built from a release, those it has.
    if (process.env.NANYX_DEMOS_ZIP) assert.deepEqual(unpacked.map((demo) => demo.name), demos.map((demo) => demo.name));
    await page.goto(`${origin}/demos`);
    for (const demo of unpacked) assert.equal(await page.locator(`a[href="/demos/${demo.name}"][data-astro-reload]`).count(), 1);
    for (const demo of unpacked) {
      const demoPage = await context.newPage();
      watch(demoPage);
      await demoPage.goto(`${origin}/demos/${demo.name}`);
      assert.equal(await demoPage.evaluate(() => globalThis.crossOriginIsolated), true);
      if (demo.name === "nim") {
        // Drawn, and a human's move answered by Bob, who plays perfectly, after a pause: from 9 sticks he takes 1.
        await demoPage.waitForSelector(".heap", { timeout: 60_000 });
        assert.equal(await demoPage.title(), "Nim");
        await demoPage.locator(".take-button", { hasText: "Take 3 sticks" }).click();
        await demoPage.locator(".moves li", { hasText: "Bob took 1" }).waitFor({ timeout: 10_000 });
      }
      if (demo.name === "lost-ping") {
        // Drawn, and started by a key pressed with nothing focused, as a game is played.
        await demoPage.waitForSelector(".room", { timeout: 60_000 });
        assert.equal(await demoPage.title(), "Lost Ping");
        await demoPage.keyboard.press(" ");
        await demoPage.waitForSelector(".robot.running, .robot.crashed", { timeout: 10_000 });
      }
      if (demo.name === "stowage") {
        // Drawn, and started by a key, when a load comes into the hold.
        await demoPage.waitForSelector(".hold", { timeout: 60_000 });
        assert.equal(await demoPage.title(), "Stowage");
        await demoPage.keyboard.press("Enter");
        await demoPage.waitForSelector(".hold .cell.falling", { timeout: 10_000 });
      }
      if (demo.name === "glowworm") {
        // Drawn, and started by an arrow pressed with nothing focused, which lands the first firefly.
        await demoPage.waitForSelector(".cave", { timeout: 60_000 });
        assert.equal(await demoPage.title(), "Glowworm");
        await demoPage.keyboard.press("ArrowUp");
        await demoPage.waitForSelector(".firefly", { timeout: 10_000 });
      }
      if (demo.name === "thaw") {
        // Drawn, and started by a key, which rests the ember on the brazier to be served, and serves it.
        await demoPage.waitForSelector(".field", { timeout: 60_000 });
        assert.equal(await demoPage.title(), "Thaw");
        await demoPage.keyboard.press(" ");
        await demoPage.waitForSelector(".banner.hint", { timeout: 10_000 });
        await demoPage.keyboard.press(" ");
        await demoPage.waitForSelector(".ember.flying", { timeout: 10_000 });
      }
      if (demo.name === "unfold") {
        // Drawn with its first sample as a tree, a key clicked runs the query of its path, and a mistake typed is shown.
        await demoPage.waitForSelector(".tree", { timeout: 60_000 });
        assert.equal(await demoPage.title(), "Unfold");
        await demoPage.locator(".tree .key", { hasText: '"name"' }).first().click();
        await demoPage.locator(".result", { hasText: "Riverside Library" }).waitFor({ timeout: 10_000 });
        await demoPage.locator(".source").fill('{"a": [1, 2,]}');
        await demoPage.locator(".status.bad", { hasText: "Line 1, column 13" }).waitFor({ timeout: 10_000 });
      }
      if (demo.name === "reckon") {
        // Drawn, with the example's speeds worked out, and a change in the formula bar works out the cells that read it.
        await demoPage.waitForSelector(".cell.number", { timeout: 60_000 });
        assert.equal(await demoPage.title(), "Reckon");
        // B2 is selected once the formula bar shows its text, which the bar's field must hold before it is typed over.
        await demoPage.click(".row:nth-child(3) .cell:nth-child(3)");
        await demoPage.waitForFunction(() => document.querySelector(".formula")?.value === "5 km", null, { timeout: 10_000 });
        await demoPage.fill(".formula", "10 km");
        await demoPage.press(".formula", "Enter");
        await demoPage.waitForFunction(
          () => document.querySelector(".row:nth-child(3) .cell:nth-child(5)")?.textContent === "24 km/h",
          null,
          { timeout: 10_000 },
        );
      }
      await demoPage.close();
    }
  }],
  ["an example that reads input gets only the playground link", async () => {
    const tree = { type: "root", children: [{ type: "code", lang: "nanyx", meta: "", value: "match readLine()\n  | #some(line) -> println(line)\n  | _ -> ()" }] };
    remarkPlaygroundLinks()(tree, { path: "/docs/src/content/tour/example.md" });
    const html = tree.children[1].value;
    assert.match(html, /data-reads-input/);
    await page.goto(`${origin}/docs/tour/variables`);
    await page.locator(".tour-run-button").first().waitFor();
    await page.evaluate((bar) => {
      document.querySelector(".prose")?.insertAdjacentHTML("beforeend", "<pre><code>readLine()</code></pre>" + bar);
      document.dispatchEvent(new Event("astro:page-load"));
    }, html);
    const added = page.locator("[data-tour-run]").last();
    assert.equal(await added.locator(".tour-run-button").count(), 0);
    assert.equal(await added.locator(".tour-run-open").count(), 1);
  }],
];

let failures = 0;
for (const [name, test] of tests) {
  try {
    await test();
    console.log(`ok   ${name}`);
  } catch (error) {
    failures++;
    console.log(`FAIL ${name}\n${error?.stack ?? error}`);
  }
}
if (errors.length > 0) {
  failures++;
  console.log(`FAIL the page threw:\n${errors.join("\n")}`);
}
await browser.close();
server.close();
console.log(failures === 0 ? `All ${tests.length} checks passed.` : `${failures} failed.`);
process.exit(failures === 0 ? 0 : 1);
