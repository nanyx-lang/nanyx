"use strict";
Object.defineProperty(exports, "__esModule", { value: true });
exports.runTaskDefinition = runTaskDefinition;
exports.runArguments = runArguments;
exports.runDirectory = runDirectory;
exports.filesInPackages = filesInPackages;
exports.entryLines = entryLines;
exports.entryLenses = entryLenses;
const live_1 = require("./live");
/**
 * The model of a run from the editor's run buttons, apart from VS Code (`run.ts` runs it): what `nanyx run` is given
 * and where the program runs.
 */
/**
 * The definition of the task that runs `target`: of the `nanyx` task type, which the extension's `package.json` declares
 * in `taskDefinitions`, with each of these keys.
 */
function runTaskDefinition(target) {
    return { type: "nanyx", command: "run", file: target.target };
}
/** The arguments of `nanyx run` for `target`, its `dbg`s written to `dbgTo`, with `--timings` in development mode. */
function runArguments(target, dbgTo, timings) {
    return ["run", "--dbg-to", dbgTo, ...(timings ? ["--timings"] : []), target.target];
}
/**
 * The directory a run of `target` runs in: a package's own directory, or, for a script, the workspace folder it is in,
 * or else its own directory.
 */
function runDirectory(target, workspaceFolder) {
    return target.kind === "package" ? target.directory : workspaceFolder ?? target.directory;
}
/** Those of `files` that are in a package, which show the button that runs the package. */
function filesInPackages(files, packageOf = live_1.packageDirectoryOf) {
    return files.filter((file) => packageOf(file) !== undefined);
}
/** A line that marks a def as the program's entry point, `@entry`, as the compiler's `Attributes.entryAttribute` names it. */
const entryLine = /^\s*@entry\b/;
/** The lines of `text`, a file's, counted from 0, that mark a def `@entry`. */
function entryLines(text) {
    return text.split(/\r?\n/).flatMap((line, index) => (entryLine.test(line) ? [index] : []));
}
/** The lenses of `file`, whose text is `text`, above each of its `@entry`s (see `EntryLens`). */
function entryLenses(text, file, packageDirectory) {
    return entryLines(text).map((line) => ({ line, runs: packageDirectory ? "package" : "file", debugs: packageDirectory ?? file }));
}
//# sourceMappingURL=runTarget.js.map