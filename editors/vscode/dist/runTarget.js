"use strict";
Object.defineProperty(exports, "__esModule", { value: true });
exports.runTaskDefinition = runTaskDefinition;
exports.runArguments = runArguments;
exports.runDirectory = runDirectory;
exports.filesInPackages = filesInPackages;
exports.entryLine = entryLine;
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
function entryLine(text) {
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
/** The lenses of `file`, whose text is `text`, above its first entry point (see `EntryLens`). */
function entryLenses(text, file, packageDirectory) {
    const line = entryLine(text);
    return line === undefined ? [] : [{ line, runs: packageDirectory ? "package" : "file", debugs: packageDirectory ?? file }];
}
//# sourceMappingURL=runTarget.js.map