// Loads the compiler built for the browser and hands it the files it reads from beside itself (see
// `BrowserCompiler.AddFile`): the checked library, unless `library` is false, every file of the packages the compiler
// ships, as `package-files.txt`, which the build writes, lists them, and the lint builds it ships, as
// `lint-build-files.txt` lists them. It fetches them from its own directory, wherever the page that loads it is, as the
// docs site's playground loads it from `/playground/compiler/`. It runs the lint builds of the linters a program turns
// on for the compiler (`BrowserLinter`), with the browser's WebAssembly engine.

/**
 * The compiler, ready: `compile(source)` gives `{ wasm, diagnostics, checkMs, emitMs, assembleMs, wat }`, `wasm` the
 * bytes and `wat` the WebAssembly text; `check(source)` gives the diagnostics an editor shows as the code is typed, each
 * `{ code, headline, body, error, file, from, to }`, `from` and `to` where it is in `source`, or null for one elsewhere.
 * `compileFiles(files)` and `checkFiles(files)` do the same for a program of several files, each `{ path, text }`, a
 * package when one of them is its manifest (`BrowserCompiler.CompileFiles`), and a diagnostic's `file` is the path of
 * the one it is in.
 */
export async function loadCompiler({ library = true } = {}) {
  const { dotnet } = await import("./_framework/dotnet.js");
  const runtime = await dotnet.create();
  let exports;
  runtime.setModuleImports("lint-runner", lintRunner(() => exports.BrowserLinter));
  exports = await runtime.getAssemblyExports(runtime.getConfig().mainAssemblyName);
  const beside = (file) => new URL(file, import.meta.url);
  const listed = async (list) => {
    const response = await fetch(beside(list));
    return response.ok ? (await response.text()).split("\n").map((line) => line.trim()).filter((line) => line) : [];
  };
  const files = [...(library ? ["checked-library.bin"] : []), ...(await listed("package-files.txt")), ...(await listed("lint-build-files.txt"))];
  const contents = await Promise.all(files.map(async (file) => new Uint8Array(await (await fetch(beside(file))).arrayBuffer())));
  files.forEach((file, index) => exports.BrowserCompiler.AddFile(file, contents[index]));
  const compiled = (json) => {
    const outcome = JSON.parse(json);
    return { ...outcome, wasm: outcome.wasm ? Uint8Array.from(atob(outcome.wasm), (c) => c.charCodeAt(0)) : null };
  };
  const paths = (files) => files.map((file) => file.path);
  const texts = (files) => files.map((file) => file.text);
  return {
    compile: (source) => compiled(exports.BrowserCompiler.Compile(source)),
    check: (source) => JSON.parse(exports.BrowserCompiler.Check(source)).diagnostics,
    compileFiles: (files) => compiled(exports.BrowserCompiler.CompileFiles(paths(files), texts(files))),
    checkFiles: (files) => JSON.parse(exports.BrowserCompiler.CheckFiles(paths(files), texts(files))).diagnostics,
  };
}

/**
 * The functions `BrowserLinter` imports, `load` and `run`, which compile a lint build and lint a module with it, as the
 * CLI's runtime does with Wasmtime (`Nanyx.Runtime.WasmLinter`): `linter()` is `BrowserLinter`'s exports, which answer
 * the build's questions about the module and take what it reports, or why it failed. A run is synchronous, inside the
 * compile that asked for it, so the build is compiled synchronously too, which a browser allows off its main thread, in
 * the compiler's worker, and on it for a module of up to 8 MB. Nothing stops a linter that never ends: the playground runs
 * only the linters the compiler ships.
 */
function lintRunner(linter) {
  /** Each lint build compiled, by the number `load` gives it. */
  const builds = [];
  const decoder = new TextDecoder();
  return {
    load(wasm) {
      try {
        builds.push(new WebAssembly.Module(wasm));
        return builds.length - 1;
      } catch (error) {
        linter().Fail(`its lint build isn't a valid module: ${error.message}`);
        return -1;
      }
    },
    run(build, start) {
      let memory;
      const bytes = (address, length) => new Uint8Array(memory().buffer, address, length);
      // The answer to the last question, which `answer` writes into the module's memory.
      let pending = null;
      // A crash's message, which the runtime's code gives `nanyx:crash` before it traps.
      let crashed = null;
      const imports = {
        "nanyx:lint": {
          ask: (address, length) => {
            pending = linter().Answer(bytes(address, length).slice());
            if (pending === null) throw new Error("unanswered");
            return pending.length;
          },
          answer: (address) => bytes(address, pending.length).set(pending),
          report: (address, length) => linter().Report(bytes(address, length).slice()),
        },
        "nanyx:crash": {
          report: (address, length) => {
            crashed = decoder.decode(bytes(address, length));
          },
          deferred: () => {},
          // What a failed `assert(a == b)` expected and what came back, which a lint build has no use for.
          compared: () => {},
        },
        // The runtime's code writes a crash's message to stderr too, which `nanyx:crash` has already given.
        wasi_snapshot_preview1: {
          fd_write: (fd, iovs, count, written) => {
            const view = new DataView(memory().buffer);
            let total = 0;
            for (let i = 0; i < count; i++) total += view.getUint32(iovs + i * 8 + 4, true);
            view.setUint32(written, total, true);
            return 0;
          },
        },
      };
      try {
        // The build lints the module in its start, which it exports, so that its imports can read its memory.
        const instance = new WebAssembly.Instance(builds[build], imports);
        memory = () => instance.exports.memory;
        if (typeof instance.exports[start] !== "function") throw new Error(`its lint build exports no '${start}'`);
        instance.exports[start]();
      } catch (error) {
        // An unanswered question has said why already, and the first reason given is the one kept.
        linter().Fail(crashed !== null ? `it crashed: ${crashed}` : String(error.message ?? error));
      }
    },
  };
}
