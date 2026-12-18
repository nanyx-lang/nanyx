import { LiveTarget, packageDirectoryOf } from "./live";

/**
 * The model of a run from the editor's run buttons, apart from VS Code (`run.ts` runs it): what `nanyx run` is given
 * and where the program runs.
 */

/**
 * The definition of the task that runs `target`: of the `nanyx` task type, which the extension's `package.json` declares
 * in `taskDefinitions`, with each of these keys.
 */
export function runTaskDefinition(target: LiveTarget): { type: "nanyx"; command: "run"; file: string } {
  return { type: "nanyx", command: "run", file: target.target };
}

/** The arguments of `nanyx run` for `target`, its `dbg`s written to `dbgTo`, with `--timings` in development mode. */
export function runArguments(target: LiveTarget, dbgTo: string, timings: boolean): string[] {
  return ["run", "--dbg-to", dbgTo, ...(timings ? ["--timings"] : []), target.target];
}

/**
 * The directory a run of `target` runs in: a package's own directory, or, for a script, the workspace folder it is in,
 * or else its own directory.
 */
export function runDirectory(target: LiveTarget, workspaceFolder: string | undefined): string {
  return target.kind === "package" ? target.directory : workspaceFolder ?? target.directory;
}

/** Those of `files` that are in a package, which show the button that runs the package. */
export function filesInPackages(files: string[], packageOf: (file: string) => string | undefined = packageDirectoryOf): string[] {
  return files.filter((file) => packageOf(file) !== undefined);
}

/** A line that marks a def as the program's entry point, `@entry`, as the compiler's `Attributes.entryAttribute` names it. */
const entryLine = /^\s*@entry\b/;

/** The lines of `text`, a file's, counted from 0, that mark a def `@entry`. */
export function entryLines(text: string): number[] {
  return text.split(/\r?\n/).flatMap((line, index) => (entryLine.test(line) ? [index] : []));
}

/**
 * The **Run** and **Debug** lenses above an `@entry` of `file`, in the package of `packageDirectory` if it is in one:
 * the line each goes above; what **Run** runs, the package, as the editor's **Run the current package** button does, or
 * else the file; and what **Debug** debugs, the package's directory or else the file, so the program runs where **Run**
 * runs it.
 */
export interface EntryLens {
  line: number;
  runs: "package" | "file";
  debugs: string;
}

/** The lenses of `file`, whose text is `text`, above each of its `@entry`s (see `EntryLens`). */
export function entryLenses(text: string, file: string, packageDirectory: string | undefined): EntryLens[] {
  return entryLines(text).map((line) => ({ line, runs: packageDirectory ? "package" : "file", debugs: packageDirectory ?? file }));
}
