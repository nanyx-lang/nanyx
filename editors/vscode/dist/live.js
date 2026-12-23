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
exports.migratedSettings = migratedSettings;
exports.packageDirectoryOf = packageDirectoryOf;
exports.targetOf = targetOf;
exports.isOn = isOn;
exports.testsOn = testsOn;
exports.liveArguments = liveArguments;
exports.liveTestArguments = liveTestArguments;
exports.testsSubjectOf = testsSubjectOf;
exports.taskName = taskName;
exports.watchMark = watchMark;
exports.heldBackBy = heldBackBy;
exports.showRow = showRow;
exports.rowsOf = rowsOf;
const fs = __importStar(require("fs"));
const path = __importStar(require("path"));
/**
 * The switches the workspace remembers as on, by script or package: `run` and `tests` as they are kept, with what an
 * older extension kept, one switch for both, `old`, turned into both.
 */
function migratedSettings(old, run, tests) {
    return { run: { ...old, ...run }, tests: { ...old, ...tests } };
}
/** The directory of the package `file` is in, by the nearest `.nyxp` manifest at or above its directory, if it has one. */
function packageDirectoryOf(file, exists = fs.readdirSync) {
    let directory = path.dirname(file);
    for (;;) {
        let names = [];
        try {
            names = exists(directory);
        }
        catch {
            names = [];
        }
        if (names.some((name) => name.endsWith(".nyxp"))) {
            return directory;
        }
        const parent = path.dirname(directory);
        if (parent === directory) {
            return undefined;
        }
        directory = parent;
    }
}
/** What a save of `file` re-runs: its package, if it is in one, or else the file as a script. */
function targetOf(file, packageDirectory) {
    return packageDirectory
        ? { key: packageDirectory, target: packageDirectory, directory: packageDirectory, name: path.basename(packageDirectory), kind: "package" }
        : { key: file, target: file, directory: path.dirname(file), name: path.basename(file), kind: "script" };
}
/** Whether live mode runs the target's entry point: only where it has one and the user started live mode for it. */
function isOn(info, setting) {
    return info !== undefined && info.entry !== null && setting === true;
}
/**
 * Whether a file's tests re-run on a save: only where it has some and the user started live mode for its script or
 * package. A live run keeps an `#io` test's files in memory (`nanyx test --files-in-memory`).
 */
function testsOn(tests, setting) {
    return tests !== undefined && tests.count > 0 && setting === true;
}
/**
 * The arguments of `nanyx run --watch` for live mode's task for `target`, each run's `dbg`s written to `dbgTo`, and
 * every value with `every`.
 */
function liveArguments(target, dbgTo, show = "dbg") {
    return ["run", "--watch", "--dbg-to", dbgTo, ...(show === "every" ? ["--show-values"] : []), "--files-in-memory", target];
}
/**
 * The arguments of `nanyx test --watch` for live mode's task for the tests of `subject`, a file or, with `impacted`, a
 * package's directory or a script, each stopped after `timeoutSeconds` (`nanyx.live.timeLimit`), recording which places
 * each test runs when `coverage` (`nanyx.testing.coverage`). With `impacted`, each run runs only the tests a change
 * reaches (`nanyx test --impacted`), which records coverage too.
 */
function liveTestArguments(subject, timeoutSeconds, coverage = false, impacted = false) {
    const recording = impacted ? ["--impacted"] : coverage ? ["--coverage"] : [];
    return ["test", "--watch", "--format", "json", "--files-in-memory", ...recording, "--timeout", String(timeoutSeconds), subject];
}
/**
 * What live mode's task for tests runs, given whether it runs what a change reaches (`impacted`): with it, the tests of
 * the whole script or package `target`, of which a save re-runs those the change reaches; without it, an older
 * compiler's, the tests written in `file` alone.
 */
function testsSubjectOf(target, file, impacted) {
    return impacted ? target.target : file;
}
/** What a task of live mode is called, in VS Code's list of running tasks: its run's, or `testsOf`'s tests'. */
function taskName(target, testsOf) {
    return testsOf === undefined ? `Nanyx live: ${target.name}` : `Nanyx live tests: ${path.basename(testsOf)}`;
}
/**
 * What a line `nanyx run --watch` or `nanyx test --watch` writes to stderr says of its runs: that run `number` has
 * started, `[watch] Run 2: src/main.nyx changed`, or ended, `[watch] Run 2 ended in ...` or `[watch] Run 2 stopped
 * after ...`; none for any other line.
 */
function watchMark(line) {
    const found = /^\[watch\] Run (\d+)(:| ended| stopped)/.exec(line);
    return found ? { number: Number(found[1]), ended: found[2] !== ":" } : undefined;
}
/** The contexts `info`'s entry point requires beyond `Console`, `Async` and `FileSystem`, which a live run uses for real. */
function heldBackBy(info) {
    const offered = new Set(["Async", "Console", "FileSystem"]);
    return info.contexts.filter((context) => !offered.has(context));
}
/** The sidebar's row that says what a live run shows, `show`, which switches it. */
function showRow(show) {
    return show === "every"
        ? { label: "Shows every value", description: "each def and statement", tooltip: "A live run shows every value its code binds or gives, as = 84 at the end of its line (nanyx run --show-values). Switch to show only what dbg writes." }
        : { label: "Shows dbg values", description: "what dbg writes", tooltip: "A live run shows what each dbg writes, as ⦚ 84 at the end of its line. Switch to show every value its code binds or gives." };
}
/**
 * What the sidebar says of `target`, whose entry point is `info`, run live when `on` showing `show`, and of the tests
 * of its active file, `tests`, re-run when `testsAreOn`.
 */
function rowsOf(target, info, on, tests, testsAreOn = false, show = "dbg") {
    const hasEntry = info !== undefined && info.entry !== null;
    const hasTests = tests !== undefined && tests.count > 0;
    if (!hasEntry && !hasTests) {
        return [
            {
                label: "No entry point or tests",
                description: target.name,
                tooltip: "Live mode re-runs a script, or a package's program, and a file's tests, on every save."
            }
        ];
    }
    const rows = [];
    if (hasEntry) {
        rows.push({
            label: on ? "Live run is on" : "Live run is off",
            description: target.name,
            tooltip: on
                ? `Its task, ${taskName(target)}, re-runs the program on every save. Stop it with Nanyx: Stop live run, or stop the task.`
                : "Start it with Nanyx: Start live run to re-run the program on every save, in a task of its own."
        });
        rows.push(showRow(show), {
            label: "Needs",
            description: info.contexts.length > 0 ? info.contexts.join(", ") : "no contexts",
            tooltip: "The contexts the entry point requires, from its type."
        }, {
            label: "Files are in memory",
            description: "writes never reach the disk",
            tooltip: "A live run reads the real files, and keeps what it writes, appends, makes and deletes in memory (nanyx run --files-in-memory)."
        }, {
            label: "Input is empty",
            description: "readLine sees the end of input",
            tooltip: "A live run is given no input."
        });
        const held = heldBackBy(info);
        if (held.length > 0) {
            rows.push({
                label: "Runs for real",
                description: held.join(", "),
                tooltip: on
                    ? `Live mode is on for this ${target.kind}, so these run as they do in a terminal, on every save.`
                    : `Started, a live run uses ${held.join(", ")} for real, as in a terminal, on every save.`
            });
        }
    }
    if (hasTests) {
        const last = tests.last ? `, last run: ${tests.last.passed} passed, ${tests.last.failed} failed` : "";
        const reaches = "a save re-runs those its change reaches (nanyx test --impacted)";
        rows.push({
            label: testsAreOn ? "Live tests are on" : "Live tests are off",
            description: target.name,
            tooltip: testsAreOn
                ? "Their task re-runs them on every save, in the Testing view. Stop it with Nanyx: Stop live tests, the Testing view's continuous run, or by stopping the task."
                : "Start them with Nanyx: Start live tests, or the Testing view's continuous run, to re-run them on every save."
        });
        rows.push({
            label: "Tests",
            description: `${tests.count} in this ${tests.wholeTarget ? target.kind : "file"}${last}`,
            tooltip: tests.wholeTarget
                ? testsAreOn
                    ? `Their task watches them all: ${reaches}, in the Testing view.`
                    : `Once live mode is started, ${reaches}.`
                : testsAreOn
                    ? "Their task re-runs them on every save, in the Testing view."
                    : "They re-run on every save once live mode is started."
        });
        if (tests.io > 0) {
            rows.push({
                label: "Files are in memory",
                description: `for ${tests.io} #io test${tests.io === 1 ? "" : "s"} too`,
                tooltip: "A @test(#io) test reads the real files, and keeps what it writes, appends, makes and deletes in memory (nanyx test --files-in-memory)."
            });
        }
    }
    return rows;
}
//# sourceMappingURL=live.js.map