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

/** A line that starts with an attribute, with its name. */
const attributeLine = /^\s*@(\w+)/;

/** A line that starts a def, perhaps after attributes. */
const defLine = /^\s*(@\w+(\([^)]*\))?\s+)*(export\s+)?def\b/;

/** The attributes that the compiler gives a meaning of its own, as its `Attributes.ownAttributes` lists them. */
const ownAttributes = new Set(["test", "extern", "component", "import", "keepsDimension", "allow", "customKeywordType", "resumes", "baseUnit", "storageUnit", "partial"]);

/**
 * The line of `text`, a file's, counted from 0, that first marks a def as an entry point of the program: with `@entry`,
 * or, under a host that names its own, as the browser host does `@model`, `@update` and `@view`, with any attribute the
 * compiler has no meaning for. None if no line does.
 */
export function entryLine(text: string): number | undefined {
  const lines = text.split(/\r?\n/);
  const found = lines.findIndex((line, index) => {
    const name = attributeLine.exec(line)?.[1];
    if (name === undefined || ownAttributes.has(name)) {
      return false;
    }
    return defLine.test(line) || defLine.test(lines.slice(index + 1).find((after) => !attributeLine.test(after) || defLine.test(after)) ?? "");
  });
  return found === -1 ? undefined : found;
}

/**
 * The **Run** and **Debug** lenses above the first entry point of `file` (see `entryLine`), in the package of `packageDirectory` if it is in one:
 * the line each goes above; what **Run** runs, the package, as the editor's **Run the current package** button does, or
 * else the file; and what **Debug** debugs, the package's directory or else the file, so the program runs where **Run**
 * runs it.
 */
export interface EntryLens {
  line: number;
  runs: "package" | "file";
  debugs: string;
}

/** The lenses of `file`, whose text is `text`, above its first entry point (see `EntryLens`). */
export function entryLenses(text: string, file: string, packageDirectory: string | undefined): EntryLens[] {
  const line = entryLine(text);
  return line === undefined ? [] : [{ line, runs: packageDirectory ? "package" : "file", debugs: packageDirectory ?? file }];
}
