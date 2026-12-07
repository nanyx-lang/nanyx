// The headless test of the playground host (#2150, #2151): it serves the published compiler page, opens `run.html` in
// headless Chromium, and has the page compile programs under the playground host and run them with the host's runner,
// in a web worker, checking what each printed and how it ended, and types input into the page's input line. From `compiler/`, after publishing the page:
//
//   dotnet publish Nanyx.Browser/Nanyx.Browser.csproj -c Release
//   node Nanyx.Browser/playground-test.mjs [<publish>/wwwroot]
//
// It needs Playwright and its Chromium (`npm install playwright` and `npx playwright install chromium`, where they
// aren't installed already). It exits with 1 when a check fails.

import assert from "node:assert/strict";
import { spawn } from "node:child_process";
import { readFileSync } from "node:fs";
import { createRequire } from "node:module";
import { createServer } from "node:net";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";

const here = dirname(fileURLToPath(import.meta.url));
const root = process.argv[2] ?? join(here, "bin", "Release", "net10.0", "publish", "wwwroot");
const { chromium } = createRequire(import.meta.url)("playwright");

/** A port nothing listens on, as the system gives it for a moment. */
const freePort = () =>
  new Promise((resolve) => {
    const server = createServer().listen(0, () => {
      const { port } = server.address();
      server.close(() => resolve(port));
    });
  });

/** The tour's hello world: the program of its `@entry` section. */
const tourHelloWorld = () => {
  const page = readFileSync(join(here, "..", "..", "docs", "src", "content", "tour", "attributes.md"), "utf8").replaceAll("\r\n", "\n");
  return page.match(/```nanyx\n(module main\n\n@entry\n[^`]*?)```/)[1];
};

/** The files of the package `examples/greeter`, each `{ path, text }`. */
const greeter = () => {
  const root = join(here, "..", "..", "examples", "greeter");
  return ["greeter.nyxp", "src/greetings.nyx", "src/main.nyx"].map((path) => ({ path, text: readFileSync(join(root, path), "utf8").replaceAll("\r\n", "\n") }));
};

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

const tests = [
  ["the tour's hello world prints, and ends with 0", async (playground) => {
    const result = await playground(tourHelloWorld());
    assert.deepEqual(result.diagnostics, []);
    assert.equal(result.stdout, "Hello, World!\n");
    assert.equal(result.stderr, "");
    assert.deepEqual(result.exit, { code: 0 });
  }],
  ["Random draws from the page's seed, as random.seeded does with the same seed", async (playground) => {
    const source = "import nanyx/random as random\n\nprintln(bits())\nprintln(random.between(1, 6))\nprintln(random.shuffle([1, 2, 3, 4, 5]))\n";
    const result = await playground(source, 42);
    assert.deepEqual(result.diagnostics, []);
    // What `random.seeded(42, ...)` prints for the same program under `nanyx run`.
    assert.equal(result.stdout, "-4767286540954276203\n4\n[5, 4, 1, 3, 2]\n");
    assert.equal((await playground(source, 42)).stdout, result.stdout);
    assert.notEqual((await playground(source, 7)).stdout, result.stdout);
  }],
  ["Clock reads the browser's time", async (playground) => {
    const result = await playground("println(now() \\since(Instant.epoch) > 1_700_000_000s)\ndef start = ticks()\nprintln(ticks() >= start)\n");
    assert.deepEqual(result.diagnostics, []);
    assert.equal(result.stdout, "true\ntrue\n");
  }],
  ["a program that crashes shows its message, after what it printed, and ends with 1", async (playground) => {
    const result = await playground('println("before")\ndef xs = [1, 2]\nprintln(list.at(xs, 5) \\orCrash("no fifth element"))\n');
    assert.deepEqual(result.diagnostics, []);
    assert.equal(result.stdout, "before\n");
    assert.match(result.stderr, /crash: no fifth element/);
    assert.equal(result.exit.code, 1);
  }],
  ["dbg goes to the page apart from what the program writes", async (playground) => {
    const result = await playground('def answer = dbg(21 * 2)\neprintln("err")\nprintln(answer)\n');
    assert.equal(result.stdout, "42\n");
    assert.equal(result.stderr, "err\n");
    assert.deepEqual(result.dbg, [{ file: "main.nyx", line: 1, column: 14, text: "42" }]);
    assert.deepEqual(result.exit, { code: 0 });
  }],
  ["a program that needs FileSystem doesn't compile, with an error naming the host", async (playground) => {
    const result = await playground('::install nanyx.fs\n\nimport nanyx.fs/file as file\nimport nanyx.fs/path as path\n\nignore(file.read(path.of("notes.txt")))\n');
    assert.equal(result.exit, null);
    assert.equal(result.diagnostics.length, 1);
    assert.match(result.diagnostics[0], /^NYX0205: .*'nanyx\.playground\.host\/playground\.host' does not provide/);
  }],
  ["the page is cross-origin isolated, so programs can read input", async (_, page) => {
    assert.equal(await page.evaluate(() => window.playground.canReadInput), true);
  }],
  ["lines typed into the input line reach readLine, and Ctrl+D ends the input", async (_, page) => {
    await page.fill("#source", echo);
    await page.click("#run");
    for (const line of ["first", "second"]) {
      await page.locator("#stdin").waitFor({ state: "visible" });
      await page.fill("#stdin", line);
      await page.press("#stdin", "Enter");
    }
    await page.locator("#stdin").waitFor({ state: "visible" });
    await page.press("#stdin", "Control+d");
    await page.locator("#run:enabled").waitFor();
    assert.equal(await page.textContent("#out"), "first\necho: first\nsecond\necho: second\nend of input\nexited with 0");
  }],
  ["readToEnd gives the rest of the input, and a line longer than the buffer arrives whole", async (_, page) => {
    const source = `match readLine()
  | #some(line) -> println("{string.length(line)} {string.take(line, 4)}")
  | _ -> println("no line")

match readToEnd()
  | #some(rest) -> print("[" ++ rest ++ "]")
  | _ -> println("no input")
`;
    // 100,000 bytes: more than the 64 KiB the runner passes at a time.
    const long = "é".repeat(50_000);
    const result = await page.evaluate(([source, text]) => window.playground.runWithInput(source, text), [source, `${long}\nb\n\nc\n`]);
    assert.deepEqual(result.diagnostics, []);
    assert.equal(result.stdout, "100000 éé\n[b\n\nc\n]");
    assert.deepEqual(result.exit, { code: 0 });
  }],
  ["Check gives each diagnostic's code, headline and place in the code, for the editor to underline", async (_, page) => {
    const source = 'println("ok")\nprintln(1 + "a")\n';
    const diagnostics = await page.evaluate((source) => window.playground.check(source), source);
    assert.equal(diagnostics.length, 1);
    const [diagnostic] = diagnostics;
    assert.match(diagnostic.code, /^NYX\d{4}$/);
    assert.equal(diagnostic.error, true);
    assert.ok(diagnostic.headline.length > 0 && diagnostic.body.length > 0);
    assert.equal(source.slice(diagnostic.from, diagnostic.to), '1 + "a"');
  }],
  ["Check gives no diagnostics for code that compiles", async (_, page) => {
    assert.deepEqual(await page.evaluate(() => window.playground.check('println("ok")\n')), []);
  }],
  ["Compile gives the WebAssembly text the module is assembled from, and none for code that doesn't compile", async (_, page) => {
    const wat = await page.evaluate(() => window.playground.wat('println("the text")\n'));
    assert.match(wat, /^\(module/);
    assert.match(wat, /__nanyx_start/);
    assert.equal(await page.evaluate(() => window.playground.wat('println(1 + "a")\n')), null);
  }],
  ["a program that turns on nanyx.lint is linted by the lint build the compiler ships, run by the browser", async (playground, page) => {
    const source = '::linter nanyx.lint\n\ndef unused = 1\n\nprintln("linted")\n';
    const result = await playground(source);
    assert.equal(result.diagnostics.length, 1);
    assert.match(result.diagnostics[0], /^default\/unusedPrivateDefinitions: /);
    assert.equal(result.stdout, "linted\n");
    const [diagnostic] = await page.evaluate((source) => window.playground.check(source), source);
    assert.equal(diagnostic.code, "default/unusedPrivateDefinitions");
    assert.equal(diagnostic.error, false);
    assert.equal(source.slice(diagnostic.from, diagnostic.to), "unused");
    // Each compile lints in an instance of its own, with the build compiled once.
    assert.equal((await playground(source)).diagnostics.length, 1);
  }],
  ["a package of several files, examples/greeter, builds from its files under the playground host and runs", async (playground) => {
    const result = await playground(greeter());
    assert.deepEqual(result.diagnostics, []);
    assert.equal(result.stdout, "Hello, Ada!\nHello, Grace!\nHello, Barbara!\nGoodbye, everyone.\n");
    assert.deepEqual(result.exit, { code: 0 });
  }],
  ["a package's diagnostics name their file, and Check places them in it", async (playground, page) => {
    const files = greeter().map((file) => {
      if (file.path !== "src/greetings.nyx") return file;
      const text = file.text.replace('"Hello, {p.name}!"', '"Hello, " ++ 1');
      assert.notEqual(text, file.text, 'src/greetings.nyx has no "Hello, {p.name}!" for this test to make a type error of');
      return { ...file, text };
    });
    const result = await playground(files);
    assert.equal(result.exit, null);
    assert.match(result.diagnostics[0], /^src\/greetings\.nyx: NYX\d{4}: /);
    const diagnostics = await page.evaluate((files) => window.playground.checkFiles(files), files);
    const inGreetings = diagnostics.find((diagnostic) => diagnostic.file === "src/greetings.nyx");
    assert.ok(inGreetings, JSON.stringify(diagnostics));
    const text = files.find((file) => file.path === "src/greetings.nyx").text;
    assert.match(text.slice(inGreetings.from, inGreetings.to), /1/);
  }],
  ["a package built after another, at the same paths, is built from its own files", async (playground) => {
    assert.match((await playground(greeter())).stdout, /Hello, Ada!/);
    const manifest = 'package = (name = "playground", version = "0.1.0", sources = ["src/**/*.nyx"])\nhost = (package = "nanyx.playground.host")\n';
    const result = await playground([
      { path: "playground.nyxp", text: manifest },
      { path: "src/main.nyx", text: 'module main\n\n@entry\ndef main = {\n  println("still runs")\n}\n' },
      { path: "src/shapes.nyx", text: "module shapes\n\n" },
    ]);
    assert.deepEqual(result.diagnostics, []);
    assert.equal(result.stdout, "still runs\n");
  }],
  ["checks of a script and of a package between compiles of the package leave each compile its own files", async (playground, page) => {
    const manifest = 'package = (name = "playground", version = "0.1.0", sources = ["src/**/*.nyx"])\n';
    for (let time = 1; time <= 5; time++) {
      const script = [{ path: "main.nyx", text: `println("script ${time}")\n` }];
      const files = [
        { path: "playground.nyxp", text: manifest },
        { path: "src/main.nyx", text: `module main\n\n@entry\ndef main = {\n  println("package ${time}")\n}\n` },
        { path: `src/shapes${time}.nyx`, text: `module shapes${time}\n\n` },
      ];
      assert.deepEqual(await page.evaluate((files) => window.playground.checkFiles(files), script), []);
      assert.deepEqual(await page.evaluate((files) => window.playground.checkFiles(files), files), []);
      const result = await playground(files);
      assert.deepEqual(result.diagnostics, [], `time ${time}`);
      assert.equal(result.stdout, `package ${time}\n`, `time ${time}`);
    }
  }],
  ["one file, given as files, runs as a script", async (playground) => {
    const result = await playground([{ path: "main.nyx", text: 'println("one file")\n' }]);
    assert.deepEqual(result.diagnostics, []);
    assert.equal(result.stdout, "one file\n");
  }],
  ["several files with no manifest don't compile, saying a package needs one", async (playground) => {
    const result = await playground([{ path: "a.nyx", text: 'println("a")\n' }, { path: "b.nyx", text: 'println("b")\n' }]);
    assert.equal(result.exit, null);
    assert.match(result.diagnostics[0], /needs a manifest/);
  }],
  ["Stop ends a program that never does", async (_, page) => {
    const result = await page.evaluate(() => window.playground.runAndStopAfter("def spin: int -> int = { n -> spin(n + 1) }\n\nprintln(spin(0))\n", 500));
    assert.deepEqual(result.exit, { code: null, stopped: true });
  }],
];

const port = await freePort();
const server = spawn(process.execPath, [join(here, "serve.mjs"), root, String(port)], { stdio: ["ignore", "pipe", "inherit"] });
await new Promise((resolve) => server.stdout.once("data", resolve));
const browser = await chromium.launch();
let failed = 0;
try {
  const page = await browser.newPage();
  page.on("pageerror", (error) => console.error(`page error: ${error.message}`));
  await page.goto(`http://localhost:${port}/run.html`);
  await page.waitForFunction(() => window.playgroundReady === true, null, { timeout: 120_000 });
  const playground = (source, seed = 0) => page.evaluate(([source, seed]) => window.playground.compileAndRun(source, seed), [source, seed]);
  for (const [name, test] of tests) {
    try {
      await test(playground, page);
      console.log(`passed: ${name}`);
    } catch (error) {
      failed++;
      console.error(`FAILED: ${name}\n${error.message}`);
    }
  }
} finally {
  await browser.close();
  server.kill();
}
console.log(`${tests.length - failed} passed, ${failed} failed`);
process.exit(failed === 0 ? 0 : 1);
