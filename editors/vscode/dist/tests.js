"use strict";
var __createBinding = (this && this.__createBinding) || (Object.create ? (function(o, m, k, k2) {
    if (k2 === undefined) k2 = k;
    var desc = Object.getOwnPropertyDescriptor(m, k);
    if (!desc || ("get" in desc ? !m.__esModule : desc.writable || desc.configurable)) {
      desc = { enumerable: true, get: function() { return m[k]; } };
    }
    Object.defineProperty(o, k2, desc);
}) : (function(o, m, k, k2) {
    if (k2 === undefined) k2 = k;
    o[k2] = m[k];
}));
var __setModuleDefault = (this && this.__setModuleDefault) || (Object.create ? (function(o, v) {
    Object.defineProperty(o, "default", { enumerable: true, value: v });
}) : function(o, v) {
    o["default"] = v;
});
var __importStar = (this && this.__importStar) || (function () {
    var ownKeys = function(o) {
        ownKeys = Object.getOwnPropertyNames || function (o) {
            var ar = [];
            for (var k in o) if (Object.prototype.hasOwnProperty.call(o, k)) ar[ar.length] = k;
            return ar;
        };
        return ownKeys(o);
    };
    return function (mod) {
        if (mod && mod.__esModule) return mod;
        var result = {};
        if (mod != null) for (var k = ownKeys(mod), i = 0; i < k.length; i++) if (k[i] !== "default") __createBinding(result, mod, k[i]);
        __setModuleDefault(result, mod);
        return result;
    };
})();
Object.defineProperty(exports, "__esModule", { value: true });
exports.LineSplitter = void 0;
exports.isRow = isRow;
exports.caseTestOf = caseTestOf;
exports.rowLabel = rowLabel;
exports.chosenNames = chosenNames;
exports.parseLine = parseLine;
exports.failureShownAs = failureShownAs;
exports.modulesOf = modulesOf;
exports.rootId = rootId;
exports.moduleId = moduleId;
exports.testId = testId;
exports.reportedTests = reportedTests;
exports.isUnder = isUnder;
exports.vscodeTestId = vscodeTestId;
exports.runArguments = runArguments;
exports.runEnvironment = runEnvironment;
exports.debugRunArguments = debugRunArguments;
exports.hasEntry = hasEntry;
exports.debugFailure = debugFailure;
exports.selectionOf = selectionOf;
exports.resultOf = resultOf;
exports.buildFailureMessage = buildFailureMessage;
exports.positionOf = positionOf;
exports.isListed = isListed;
exports.ownerOf = ownerOf;
exports.mapLimited = mapLimited;
exports.liveTestLine = liveTestLine;
const path = __importStar(require("path"));
const runTarget_1 = require("./runTarget");
/** Whether `test` is a row of a test marked `@test(#cases(rows))`: whether it has a number, not none or `null`. */
function isRow(test) {
    return test.row != null;
}
/**
 * The full name of the test `test` is a row of, which `--test` runs every row of, as geometry.`doubles each` for
 * geometry.`doubles each` [2]; any other test's own.
 */
function caseTestOf(test) {
    const suffix = ` [${test.row}]`;
    return isRow(test) && test.name.endsWith(suffix) ? test.name.slice(0, -suffix.length) : test.name;
}
/** How the Testing view labels a row of a test marked `#cases`, under its test: its number, `[2]`. */
function rowLabel(row) {
    return `[${row}]`;
}
/**
 * The names of `tests` that `isChosen` chooses, by the test's full name: a test's own, and each row of a test marked
 * `#cases` whose own name or whose test's is chosen.
 */
function chosenNames(tests, isChosen) {
    return tests.filter((test) => isChosen(test.name) || (isRow(test) && isChosen(caseTestOf(test)))).map((test) => test.name);
}
/** One line of `nanyx test --format json` as an event; none for a line that isn't one, such as a blank one. */
function parseLine(line) {
    const trimmed = line.trim();
    if (!trimmed.startsWith("{")) {
        return undefined;
    }
    try {
        const parsed = JSON.parse(trimmed);
        switch (parsed?.type) {
            case "start":
            case "summary": {
                const seed = /"seed":\s*(\d+)/.exec(trimmed);
                return (seed ? { ...parsed, seed: seed[1] } : parsed);
            }
            case "diagnostic":
            case "test":
                return parsed;
            case "functions":
                return Array.isArray(parsed.functions) ? parsed : undefined;
            case "points":
                return Array.isArray(parsed.files) ? parsed : undefined;
            case "coverage":
                return Array.isArray(parsed.tests) ? parsed : undefined;
            default:
                return undefined;
        }
    }
    catch {
        return undefined;
    }
}
/** Splits a process's output, which arrives in pieces, into whole lines. */
class LineSplitter {
    constructor() {
        this.pending = "";
    }
    /** The lines `chunk` completes. */
    push(chunk) {
        const text = this.pending + chunk;
        const lines = text.split(/\r?\n/);
        this.pending = lines.pop() ?? "";
        return lines;
    }
    /** What is left once the output ends. */
    end() {
        const rest = this.pending;
        this.pending = "";
        return rest === "" ? [] : [rest];
    }
}
exports.LineSplitter = LineSplitter;
/**
 * What the Testing view shows for a package whose tests couldn't be listed: its first error as the item's description,
 * every error in its message, and the place clicking the item opens, the first error's, or else the manifest's top.
 */
function failureShownAs(failure) {
    const described = (error) => `error ${error.code}: ${error.message}`;
    const first = failure.errors[0];
    const placed = failure.errors.find((error) => error.file !== undefined && error.line !== undefined);
    const lines = failure.errors.map((error) => error.file !== undefined && error.line !== undefined ? `${error.file}:${error.line}:${error.column ?? 1}: ${described(error)}` : described(error));
    const place = placed
        ? positionOf(path.dirname(placed.file), placed.file, placed.line, placed.column)
        : failure.manifest !== undefined
            ? positionOf(path.dirname(failure.manifest), failure.manifest, 1)
            : undefined;
    return {
        description: first ? described(first) : failure.error.split(/\r?\n/)[0],
        message: lines.length > 0 ? `The tests can't be listed:\n${lines.join("\n")}` : `The tests can't be listed: ${failure.error}`,
        place
    };
}
/**
 * `tests` by module, the modules in the order their first tests are listed, and each module's tests by where they are
 * written, the rows of a test marked `#cases` by their numbers.
 */
function modulesOf(tests) {
    const byModule = new Map();
    for (const test of tests) {
        const found = byModule.get(test.module) ?? [];
        found.push(test);
        byModule.set(test.module, found);
    }
    return [...byModule].map(([module, moduleTests]) => ({
        module,
        tests: [...moduleTests].sort((a, b) => a.file.localeCompare(b.file) || a.line - b.line || a.column - b.column || (a.row ?? 0) - (b.row ?? 0))
    }));
}
/** The ID of the test item of a package's root (its manifest's directory, or a script's path). */
function rootId(root) {
    return root;
}
/**
 * The ID of the test item of the module `module` of the package at `root`. VS Code refuses an ID with a NUL in it, which
 * it uses to join the IDs of an item's parents, so the parts are joined with `|`, which no path can hold.
 */
function moduleId(root, module) {
    return `${root}|module|${module}`;
}
/** The ID of the test item of the test whose full name is `name`, of the package at `root`, joined as `moduleId`'s. */
function testId(root, name) {
    return `${root}|test|${name}`;
}
/**
 * The tests a run of a whole script's or package's watch reports, by full name: those its `start` says a change reaches,
 * `impacted`, or, from a compiler without `--impacted` or when the tests didn't build, all of them, `all`; and of those,
 * with `included`, as a continuous run on a test or a file asks, only the ones it includes.
 */
function reportedTests(impacted, all, included) {
    return (impacted ?? all).filter((name) => included === undefined || included(name));
}
/**
 * Whether `item` is one of the items whose IDs are `chosen`, or is under one, by its parents: as an item a run's request
 * includes is. It goes by IDs, which stay the same when the tests are listed again, not by the request's items, which
 * a listing replaces, so that a run asked for before a listing still includes the tests it lists.
 */
function isUnder(item, chosen) {
    for (let at = item; at; at = at.parent) {
        if (chosen.has(at.id)) {
            return true;
        }
    }
    return false;
}
/**
 * The ID VS Code itself gives a test item, which its own commands name items by: the controller's ID, then the IDs of
 * the item's parents and its own, `path`, from the top, each after a NUL. It isn't part of VS Code's API, so a command
 * that takes it may not find the item in a later version, and is used where that only means falling back.
 */
function vscodeTestId(controllerId, path) {
    return [controllerId, ...path].join("\0");
}
/**
 * The arguments of `nanyx test` that run `selection` of `target`, a package's directory or a script, reporting as JSON,
 * with an `#io` test's files in memory when `filesInMemory`, as live mode runs tests, and recording which places each
 * test runs when `coverage` (see `testCoverage.ts`).
 */
function runArguments(target, selection, filesInMemory = false, coverage = false) {
    const args = ["test", target, "--format", "json", ...(filesInMemory ? ["--files-in-memory"] : []), ...(coverage ? ["--coverage"] : [])];
    switch (selection.kind) {
        case "all":
            return args;
        case "module":
            return [...args, "--module", selection.module];
        case "tests":
            // Several names go in one `--test`, one on each line.
            return [...args, "--test", selection.names.join("\n")];
    }
}
/**
 * The environment of a `nanyx test` that `runArguments` runs: `environment`, with `NANYX_SERVER` set to `1` unless the
 * user has set it, so that the run is sent to the compile server, which has the compiler warm, though its standard error
 * is a pipe and not a terminal (see "The compile server" on the docs' Command line page).
 */
function runEnvironment(environment) {
    return { ...environment, NANYX_SERVER: environment.NANYX_SERVER ?? "1" };
}
/**
 * The arguments of `nanyx test` that debug `selection` of `target`, as `runArguments` runs it, under a debugger that
 * listens on a port of 127.0.0.1 the system chooses, which `nanyx` writes to `portFile`.
 */
function debugRunArguments(target, selection, portFile) {
    return [...runArguments(target, selection), "--debug", "--dap-port", "0", "--dap-port-file", portFile];
}
/** Whether `text`, a file's, marks an entry point, as `@entry` does: a file with one is a program, debugged as one, though it has tests. */
function hasEntry(text) {
    return (0, runTarget_1.entryLine)(text) !== undefined;
}
/**
 * Why a debug run of tests ended before its debugger listened, in a line: the first error its build reported, as
 * `diagnostics`, or else why `nanyx` wrote it wouldn't start, `refused`, or else the first line it wrote to its standard
 * error, `errors`.
 */
function debugFailure(diagnostics, refused, errors) {
    const error = diagnostics.find((diagnostic) => diagnostic.severity === "error");
    if (error) {
        return `error ${error.code}: ${error.headline}: ${error.message}`;
    }
    return refused ?? (errors.split(/\r?\n/).find((line) => line.trim() !== "") || "nanyx ended before the debugger started");
}
/**
 * What one run of `target` runs, for the items chosen: all its tests if its root is chosen, a module's if that module
 * is the one thing chosen, or else the tests chosen and the tests of the modules chosen, by name.
 */
function selectionOf(root, modules, chosenModules, chosenTests) {
    if (root) {
        return { kind: "all" };
    }
    if (chosenModules.length === 1 && chosenTests.length === 0) {
        return { kind: "module", module: chosenModules[0] };
    }
    const names = new Set(chosenTests);
    for (const module of modules) {
        if (chosenModules.includes(module.module)) {
            module.tests.forEach((test) => names.add(test.name));
        }
    }
    return { kind: "tests", names: [...names] };
}
/** What `failure` expected and what came back, when it has both, as a failed `assert(a == b)` from compiler 0.73.0 does. */
function diffOf(failure) {
    return typeof failure?.expected === "string" && typeof failure.actual === "string" ? { expected: failure.expected, actual: failure.actual } : undefined;
}
/** The text of `failure`: the message it has, or else what the test wrote, or else what kind of failure it was. */
function failureText(failure, errors) {
    if (failure?.message) {
        return failure.message;
    }
    if (errors) {
        return errors;
    }
    switch (failure?.kind) {
        case "stackOverflow":
            return `It ran out of stack${failure.function ? ` in '${failure.function}'` : ""}`;
        case "outOfMemory":
            return "It ran out of memory";
        case "exited":
            return `It exited with ${failure.exitCode}`;
        default:
            return "It failed";
    }
}
/** The result of the test `event` (see `Result`): a row's failure starts with the row's values. */
function resultOf(event) {
    const result = outcomeOf(event);
    return event.values != null && result.message !== undefined ? { ...result, message: `${event.values}\n${result.message}` } : result;
}
/** The result of the test `event`, whichever test it is. */
function outcomeOf(event) {
    const output = event.output ?? "";
    const stack = event.failure?.stack ?? [];
    const place = event.failure?.place;
    switch (event.outcome) {
        case "passed":
            return { state: "passed", stack: [], output };
        case "timedOut":
            return {
                state: "failed",
                message: `It ran for longer than ${event.timeoutSeconds} seconds, and was stopped: give it longer with --timeout`,
                stack: [],
                output
            };
        case "didNotCrash":
            return { state: "failed", message: "It finished, and was expected to crash", stack: [], output };
        case "crashedOtherwise":
            return {
                state: "failed",
                message: `It was expected to crash with a message that contains "${event.expected}", and crashed with another:\n${failureText(event.failure, event.errors)}`,
                place,
                stack,
                output
            };
        default:
            return { state: "failed", message: failureText(event.failure, event.errors), place, stack, output, diff: diffOf(event.failure) };
    }
}
/** What a build that failed says, for each test it would have run: its errors, each with where it is. */
function buildFailureMessage(diagnostics) {
    const errors = diagnostics.filter((diagnostic) => diagnostic.severity === "error");
    const lines = errors.map((diagnostic) => {
        const where = diagnostic.file ? `${diagnostic.file}:${diagnostic.line}:${diagnostic.column}: ` : "";
        return `${where}error ${diagnostic.code}: ${diagnostic.headline}: ${diagnostic.message}`;
    });
    return lines.length > 0 ? `The tests can't be built:\n${lines.join("\n")}` : "The tests can't be built";
}
/**
 * Where `file`, `line` and `column`, a place the compiler wrote, is: the file from `root`, the package's directory or
 * a script's, unless it is a full path already; the line and column from 1, the column 1 where it has none.
 */
function positionOf(root, file, line, column) {
    const full = path.isAbsolute(file) ? file : path.join(root, file);
    return { path: full, line: Math.max(0, line - 1), character: Math.max(0, (column ?? 1) - 1) };
}
/**
 * Whether the tests of the package whose manifest is at `manifest` are listed, given the workspace's folders
 * (`folders`): not when a directory between its folder and it is hidden, as `.claude` or `.git` is, or is
 * `node_modules`. A repository's worktrees and tools' copies of packages are in such directories, and each would be
 * built to be listed.
 */
function isListed(manifest, folders) {
    const folder = folders.find((candidate) => isWithin(manifest, candidate));
    const relative = folder === undefined ? path.basename(manifest) : path.relative(folder, manifest);
    const directories = relative.split(/[\\/]/).slice(0, -1);
    return !directories.some((directory) => directory.startsWith(".") || directory === "node_modules");
}
/** Whether `file` is in the directory `directory`, at any depth. */
function isWithin(file, directory) {
    const relative = path.relative(directory, file);
    return relative !== "" && !relative.startsWith("..") && !path.isAbsolute(relative);
}
/**
 * Which of `targets`, packages' directories and scripts, a change to `file` lists again: the script itself, or else the
 * package deepest in the tree whose directory holds it. None for a file in none of them.
 */
function ownerOf(file, targets) {
    if (targets.includes(file)) {
        return file;
    }
    return targets
        .filter((target) => isWithin(file, target))
        .sort((a, b) => b.length - a.length)[0];
}
/** `work` done for each of `items`, at most `limit` at once, in the order of `items`. */
async function mapLimited(items, limit, work) {
    const results = new Array(items.length);
    let next = 0;
    const worker = async () => {
        while (next < items.length) {
            const index = next++;
            results[index] = await work(items[index]);
        }
    };
    await Promise.all(Array.from({ length: Math.min(limit, items.length) }, worker));
    return results;
}
/**
 * What a terminal shows of a line of `nanyx test --format json`, as live mode's task for a file's tests writes it: a
 * diagnostic as the compiler writes one, a test's outcome and name, and how many passed; none for an event a person
 * needn't see, and a line that is no event as it is.
 */
function liveTestLine(line) {
    const event = parseLine(line);
    switch (event?.type) {
        case undefined:
            return line.trim() === "" ? undefined : line;
        case "diagnostic": {
            const place = event.file ? `${event.file}${event.line ? `:${event.line}${event.column ? `:${event.column}` : ""}` : ""}: ` : "";
            return `${place}${event.severity} ${event.code}: ${event.headline}`;
        }
        case "start":
            return `Running ${event.tests} test${event.tests === 1 ? "" : "s"} in ${event.name}`;
        case "test": {
            const result = resultOf(event);
            const why = result.state === "passed" || result.message === undefined ? "" : `: ${result.message.split("\n")[0]}`;
            return `${result.state === "passed" ? "PASS" : "FAIL"} ${event.name}${why}`;
        }
        case "summary":
            return event.built ? `${event.passed} passed, ${event.failed} failed` : "The tests didn't build";
        default:
            return undefined;
    }
}
//# sourceMappingURL=tests.js.map