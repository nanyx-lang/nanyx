// The compiler built for the browser, in a worker of its own, so that the page keeps responding while it compiles:
// the first compile, the compiler's warm-up, takes seconds. `compiler.ts` starts it and posts it each program's files;
// it posts back the program's WebAssembly, transferred, and its diagnostics.

import type { ProgramFile } from "./files";

/**
 * A diagnostic as the editor shows it, the file it is in, `file`, and where it is in that file, `from` and `to`, or
 * `null` for one elsewhere. A compiler released before programs had files gives no `file`: its diagnostics are the one
 * file's.
 */
export interface EditorDiagnostic {
  code: string;
  headline: string;
  body: string;
  error: boolean;
  file?: string | null;
  from: number | null;
  to: number | null;
}

/**
 * What the page posts: load the compiler, warming it up on `warmUp`, or compile a program's `files`, or check them for
 * the editor's diagnostics, as the request `id`.
 */
export type ToCompiler =
  | { kind: "load"; base: string; warmUp?: string }
  | { kind: "compile"; id: number; files: ProgramFile[] }
  | { kind: "check"; id: number; files: ProgramFile[] };

/**
 * What the worker posts back: the compiler loaded, and whether it can check code for the editor and give a program's
 * WebAssembly text, which a compiler released before it could didn't, and whether it compiles a program of several
 * files; or why it didn't load; or the outcome of the request `id`.
 */
export type FromCompiler =
  | { kind: "loaded"; canCheck: boolean; canCompileFiles: boolean }
  | { kind: "failed"; message: string }
  | { kind: "compiled"; id: number; wasm: Uint8Array | null; diagnostics: string[]; wat: string | null }
  | { kind: "checked"; id: number; diagnostics: EditorDiagnostic[] };

interface Compiled {
  wasm: Uint8Array | null;
  diagnostics: string[];
  wat?: string | null;
}

interface LoadedCompiler {
  compile(source: string): Compiled;
  check?(source: string): EditorDiagnostic[];
  compileFiles?(files: ProgramFile[]): Compiled;
  checkFiles?(files: ProgramFile[]): EditorDiagnostic[];
}

let compiler: Promise<LoadedCompiler> | null = null;

const post = (message: FromCompiler, transfer: Transferable[] = []) => self.postMessage(message, { transfer });

/** What a compiler released before programs had files says of a program of several. */
const oneFileOnly = "This compiler release compiles a program of one file: a program of several needs a newer one.";

/** Compiles `files` with `loaded`, or with its one-file `compile` when it has no `compileFiles` and they are one file. */
function compile(loaded: LoadedCompiler, files: ProgramFile[]): Compiled {
  if (loaded.compileFiles) return loaded.compileFiles(files);
  return files.length === 1 ? loaded.compile(files[0].text) : { wasm: null, diagnostics: [oneFileOnly] };
}

/** Checks `files` with `loaded`, as `compile` compiles them; a compiler that can only check one file checks nothing else. */
function check(loaded: LoadedCompiler, files: ProgramFile[]): EditorDiagnostic[] {
  if (loaded.checkFiles) return loaded.checkFiles(files);
  return files.length === 1 ? loaded.check!(files[0].text).map((diagnostic) => ({ ...diagnostic, file: files[0].path })) : [];
}

self.addEventListener("message", (event: MessageEvent<ToCompiler>) => {
  const message = event.data;
  if (message.kind === "load") {
    compiler = (async () => {
      const { loadCompiler } = await import(/* @vite-ignore */ message.base + "compiler.js");
      const loaded: LoadedCompiler = await loadCompiler();
      if (message.warmUp !== undefined) loaded.compile(message.warmUp);
      return loaded;
    })();
    compiler.then(
      (loaded) => post({ kind: "loaded", canCheck: typeof loaded.check === "function", canCompileFiles: typeof loaded.compileFiles === "function" }),
      (error) => post({ kind: "failed", message: String(error) }),
    );
  } else if (message.kind === "compile") {
    // A compile, or a check, is posted only once the compiler has loaded.
    void compiler!.then((loaded) => {
      const { wasm, diagnostics, wat } = compile(loaded, message.files);
      post({ kind: "compiled", id: message.id, wasm, diagnostics, wat: wat ?? null }, wasm ? [wasm.buffer] : []);
    });
  } else {
    void compiler!.then((loaded) => post({ kind: "checked", id: message.id, diagnostics: check(loaded, message.files) }));
  }
});
