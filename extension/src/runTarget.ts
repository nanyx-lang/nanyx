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
