import * as fs from "fs";
import * as path from "path";

/**
 * The model of live mode, apart from VS Code (`liveMode.ts` runs it): which entry point a file belongs to, whether live
 * mode is on for it, what the sidebar says about it, and the arguments of a live run. Live mode is on only where the
 * user started it. It re-runs an entry point on every save of its file, or of any file of its package, with its files in
 * memory and no input, and shows what it printed and its `dbg` values, or, with `nanyx.live.show` set to `every`, every
 * value its code binds or gives.
 */

/** What a live run shows in the editor (`nanyx.live.show`): its `dbg`s' values, or every value its code binds or gives. */
export type LiveShow = "dbg" | "every";

/** What the language server says of a file's entry point (`nanyx/liveMode`). */
export interface LiveInfo {
  /** `statements` for a script's, `entryDefinition` for a def marked `@entry`, or none. */
  entry: "statements" | "entryDefinition" | null;
  /** The contexts the entry point requires. */
  contexts: string[];
}

/**
 * What a live run runs, which its setting is kept for: a script, by its path, or a package, by the directory of its
 * manifest, whose `@entry` any of its files' saves re-run.
 */
export interface LiveTarget {
  key: string;
  /** What `nanyx run` is given: the script, or the package's directory. */
  target: string;
  /** The directory the program runs in. */
  directory: string;
  /** What the sidebar calls it. */
  name: string;
  kind: "script" | "package";
}

/** The directory of the package `file` is in, by the nearest `.nyxp` manifest at or above its directory, if it has one. */
export function packageDirectoryOf(file: string, exists: (directory: string) => string[] = fs.readdirSync): string | undefined {
  let directory = path.dirname(file);
  for (;;) {
    let names: string[] = [];
    try {
      names = exists(directory);
    } catch {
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
export function targetOf(file: string, packageDirectory: string | undefined): LiveTarget {
  return packageDirectory
    ? { key: packageDirectory, target: packageDirectory, directory: packageDirectory, name: path.basename(packageDirectory), kind: "package" }
    : { key: file, target: file, directory: path.dirname(file), name: path.basename(file), kind: "script" };
}

/** Whether live mode runs the target's entry point: only where it has one and the user started live mode for it. */
export function isOn(info: LiveInfo | undefined, setting: boolean | undefined): boolean {
  return info !== undefined && info.entry !== null && setting === true;
}

/** The tests written in a file, as the Testing view lists them, and how its last live run of them went. */
export interface LiveTests {
  count: number;
  /** How many are marked `@test(#io)`, which run with the real `Console`, `Env` and `FileSystem`. */
  io: number;
  last?: { passed: number; failed: number };
}

/**
 * Whether a file's tests re-run on a save: only where it has some and the user started live mode for its script or
 * package. A live run keeps an `#io` test's files in memory (`nanyx test --files-in-memory`).
 */
export function testsOn(tests: LiveTests | undefined, setting: boolean | undefined): boolean {
  return tests !== undefined && tests.count > 0 && setting === true;
}

/** The arguments of `nanyx run` for a live run of `target`, its `dbg`s written to `dbgTo`, and every value with `every`. */
export function liveArguments(target: string, dbgTo: string, show: LiveShow = "dbg"): string[] {
  return ["run", "--dbg-to", dbgTo, ...(show === "every" ? ["--show-values"] : []), "--files-in-memory", target];
}

/** The contexts `info`'s entry point requires beyond `Console`, `Async` and `FileSystem`, which a live run uses for real. */
export function heldBackBy(info: LiveInfo): string[] {
  const offered = new Set(["Async", "Console", "FileSystem"]);
  return info.contexts.filter((context) => !offered.has(context));
}

/** A row of the sidebar: its text, and what it says more of on hover. */
export interface Row {
  label: string;
  description?: string;
  tooltip?: string;
}

/** The sidebar's row that says what a live run shows, `show`, which switches it. */
export function showRow(show: LiveShow): Row {
  return show === "every"
    ? { label: "Shows every value", description: "each def and statement", tooltip: "A live run shows every value its code binds or gives, as = 84 at the end of its line (nanyx run --show-values). Switch to show only what dbg writes." }
    : { label: "Shows dbg values", description: "what dbg writes", tooltip: "A live run shows what each dbg writes, as ▸ 84 at the end of its line. Switch to show every value its code binds or gives." };
}

/**
 * What the sidebar says of `target`, whose entry point is `info`, run live when `on` showing `show`, and of the tests
 * of its active file, `tests`, re-run when `testsAreOn`.
 */
export function rowsOf(target: LiveTarget, info: LiveInfo | undefined, on: boolean, tests?: LiveTests, testsAreOn = false, show: LiveShow = "dbg"): Row[] {
  const hasEntry = info !== undefined && info.entry !== null;
  const hasTests = tests !== undefined && tests.count > 0;
  if (!hasEntry && !hasTests) {
    return [
      {
        label: "No entry point or tests",
        description: target.name,
        tooltip: "Live mode re-runs a script, or a package's @entry, and a file's tests, on every save."
      }
    ];
  }
  const live = on || testsAreOn;
  const rows: Row[] = [
    {
      label: live ? "Live mode is on" : "Live mode is off",
      description: target.name,
      tooltip: live ? "It re-runs on every save. Stop it with Nanyx: Stop live mode." : "Start it with Nanyx: Start live mode to re-run on every save."
    }
  ];
  if (hasEntry) {
    rows.push(
      showRow(show),
      {
        label: "Needs",
        description: info.contexts.length > 0 ? info.contexts.join(", ") : "no contexts",
        tooltip: "The contexts the entry point requires, from its type."
      },
      {
        label: "Files are in memory",
        description: "writes never reach the disk",
        tooltip: "A live run reads the real files, and keeps what it writes, appends, makes and deletes in memory (nanyx run --files-in-memory)."
      },
      {
        label: "Input is empty",
        description: "readLine sees the end of input",
        tooltip: "A live run is given no input."
      }
    );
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
    rows.push({
      label: "Tests",
      description: `${tests.count} in this file${last}`,
      tooltip: testsAreOn ? "They re-run on every save, in the Testing view." : "They re-run on every save once live mode is started."
    });
    if (tests.io > 0) {
      rows.push({
        label: "Files are in memory",
        description: `for ${tests.io} #io test${tests.io === 1 ? "" : "s"} too`,
        tooltip:
          "A @test(#io) test reads the real files, and keeps what it writes, appends, makes and deletes in memory (nanyx test --files-in-memory)."
      });
    }
  }
  return rows;
}

/** How a live run ended, as the output channel says it. */
export function endedText(code: number | null, signal: string | null, milliseconds: number, timedOut: boolean, limitSeconds: number): string {
  if (timedOut) {
    return `Stopped after ${limitSeconds} s: give it longer with nanyx.live.timeLimit.`;
  }
  if (signal) {
    return `Stopped (${signal}).`;
  }
  return code === 0 ? `Finished in ${milliseconds} ms.` : `Ended with exit code ${code}, after ${milliseconds} ms.`;
}
