import * as path from "path";
import { entryLine } from "./runTarget";

/**
 * The test explorer's model, apart from VS Code: what `nanyx test --format json` writes, one object a line, read into
 * events; a package's listing (`nanyx test --list`) as a tree; the arguments of each run; and each test's result. The
 * controller (`testController.ts`) shows these in the editor.
 */

/** A place in a source file, from 1, as the compiler writes it: the file from the package's root, or a full path. */
export interface Place {
  file: string;
  line: number;
  column?: number;
}

/** The crash a test is marked to expect: any, `@test(#crashes)`, or one whose message contains `text`. */
export interface ExpectedCrash {
  text?: string;
}

/** A test, as a listing or a run names it. */
export interface ListedTest {
  /** Its full name, as the report writes it: geometry.`adds points`. */
  name: string;
  module: string;
  /** Its own name in its module. */
  test: string;
  file: string;
  line: number;
  column: number;
  io: boolean;
  crashes: ExpectedCrash | null;
  /**
   * For a row of a test marked `@test(#cases(rows))`, which runs as a test of its own: its number, from 1. Any other
   * test has none, which a language server before 0.80.0 writes as `null` (`nanyx/tests`), so `null` is none too.
   */
  row?: number | null;
  /** For a row, its values as they are written: `(input = 1, expected = 2)`; none, or `null`, for any other test. */
  values?: string | null;
}

/** Whether `test` is a row of a test marked `@test(#cases(rows))`: whether it has a number, not none or `null`. */
export function isRow(test: ListedTest): test is ListedTest & { row: number } {
  return test.row != null;
}

/**
 * The full name of the test `test` is a row of, which `--test` runs every row of, as geometry.`doubles each` for
 * geometry.`doubles each` [2]; any other test's own.
 */
export function caseTestOf(test: ListedTest): string {
  const suffix = ` [${test.row}]`;
  return isRow(test) && test.name.endsWith(suffix) ? test.name.slice(0, -suffix.length) : test.name;
}

/** How the Testing view labels a row of a test marked `#cases`, under its test: its number, `[2]`. */
export function rowLabel(row: number): string {
  return `[${row}]`;
}

/**
 * The names of `tests` that `isChosen` chooses, by the test's full name: a test's own, and each row of a test marked
 * `#cases` whose own name or whose test's is chosen.
 */
export function chosenNames(tests: ListedTest[], isChosen: (name: string) => boolean): string[] {
  return tests.filter((test) => isChosen(test.name) || (isRow(test) && isChosen(caseTestOf(test)))).map((test) => test.name);
}

/** A frame of a failed test's stack, innermost first. */
export interface Frame {
  function: string;
  file?: string;
  line?: number;
}

/** Why a test failed, as the compiler writes it. */
export interface Failure {
  kind: string;
  message?: string;
  /**
   * For a failed `assert(a == b)`, what was expected, `b`, and what came back, `a`, as `dbg` prints them: compiler
   * 0.73.0 and later give them.
   */
  expected?: string;
  actual?: string;
  place?: Place;
  stack?: Frame[];
  exitCode?: number;
  function?: string;
}

/** A test that ran, with how it ended. */
export interface TestRunEvent extends ListedTest {
  type: "test";
  outcome?: "passed" | "failed" | "timedOut" | "didNotCrash" | "crashedOtherwise";
  timeoutSeconds?: number;
  expected?: string;
  failure?: Failure;
  output?: string;
  errors?: string;
  /** Each `dbg` it reached, in order, its file named as a failure's place names it. */
  dbg?: { file: string; line: number; column: number; value: string; kind?: string }[];
  /** Each function a replay entered, where it starts, of those its `functions` event lists (see `entered.ts`). */
  entered?: { file: string; line: number; column: number }[];
  /**
   * With `--coverage` (compiler 0.79.0 and later), the coverage points it ran: each file's, by their numbers in that
   * file's list in the `points` event (see `testCoverage.ts`).
   */
  covered?: Record<string, number[]>;
  /** With `--coverage`, where a test that failed failed: its file, named as a place's is, and line and column, from 1. */
  failedAt?: Place;
}

/**
 * With `--coverage`, the coverage points of the run's build, after `start`: each file's, in the order they are
 * written, each `[line, column, endLine, endColumn]`, from 1, the end just after its last character.
 */
export interface PointsEvent {
  type: "points";
  files: { file: string; points: [number, number, number, number][] }[];
}

/** The functions a replay may enter, which it lists after `start` (see `entered.ts`). */
export interface FunctionsEvent {
  type: "functions";
  functions: { file: string; line: number; column: number; endLine: number; endColumn: number; name?: string }[];
}

export interface DiagnosticEvent {
  type: "diagnostic";
  code: string;
  severity: string;
  headline: string;
  message: string;
  file?: string;
  line?: number;
  column?: number;
  deferred: boolean;
}

export interface StartEvent {
  type: "start";
  name: string;
  tests: number;
  /** As written: a seed is a 64-bit number, more than a JavaScript number holds exactly. */
  seed: string;
  deferredErrors: number;
  /** With `--impacted`, the full names of the tests a change reaches, which run, and how many it doesn't reach. */
  impacted?: string[];
  notImpacted?: number;
}

/**
 * With `--coverage`, after the tests: each test the project keeps coverage of, those that didn't run among them, as its
 * last run left it, carried onto the code as it is now (see `testCoverage.ts`).
 */
export interface CoverageEvent {
  type: "coverage";
  tests: {
    name: string;
    outcome: "passed" | "failed";
    covered: Record<string, number[]>;
    failedAt?: Place & { message: string };
  }[];
}

export interface SummaryEvent {
  type: "summary";
  built: boolean;
  passed: number;
  failed: number;
  seed?: string;
}

export type TestEvent = DiagnosticEvent | StartEvent | FunctionsEvent | PointsEvent | CoverageEvent | TestRunEvent | SummaryEvent;

/** One line of `nanyx test --format json` as an event; none for a line that isn't one, such as a blank one. */
export function parseLine(line: string): TestEvent | undefined {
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
        return (seed ? { ...parsed, seed: seed[1] } : parsed) as TestEvent;
      }
      case "diagnostic":
      case "test":
        return parsed as TestEvent;
      case "functions":
        return Array.isArray(parsed.functions) ? (parsed as TestEvent) : undefined;
      case "points":
        return Array.isArray(parsed.files) ? (parsed as TestEvent) : undefined;
      case "coverage":
        return Array.isArray(parsed.tests) ? (parsed as TestEvent) : undefined;
      default:
        return undefined;
    }
  } catch {
    return undefined;
  }
}

/** Splits a process's output, which arrives in pieces, into whole lines. */
export class LineSplitter {
  private pending = "";

  /** The lines `chunk` completes. */
  push(chunk: string): string[] {
    const text = this.pending + chunk;
    const lines = text.split(/\r?\n/);
    this.pending = lines.pop() ?? "";
    return lines;
  }

  /** What is left once the output ends. */
  end(): string[] {
    const rest = this.pending;
    this.pending = "";
    return rest === "" ? [] : [rest];
  }
}

/** A package's or a script's tests, as the language server lists them, and whether its test build checked. */
export interface Listing {
  built: boolean;
  tests: ListedTest[];
  /** Why the tests couldn't be listed at all, as when the package's manifest has an error. */
  failure?: ListingFailure;
}

/**
 * An error that kept a package's tests from being listed: its code and message, and the full path of the file it is in
 * with the line and column it is at, from 1, when it has a place.
 */
export interface ListingError {
  code: string;
  message: string;
  file?: string;
  line?: number;
  column?: number;
}

/** Why a package's tests couldn't be listed: the reason, its manifest, and the errors in it, each at its place. */
export interface ListingFailure {
  error: string;
  manifest?: string;
  errors: ListingError[];
}

/**
 * What the Testing view shows for a package whose tests couldn't be listed: its first error as the item's description,
 * every error in its message, and the place clicking the item opens, the first error's, or else the manifest's top.
 */
export function failureShownAs(failure: ListingFailure): { description: string; message: string; place?: Position } {
  const described = (error: ListingError) => `error ${error.code}: ${error.message}`;
  const first = failure.errors[0];
  const placed = failure.errors.find((error) => error.file !== undefined && error.line !== undefined);
  const lines = failure.errors.map((error) =>
    error.file !== undefined && error.line !== undefined ? `${error.file}:${error.line}:${error.column ?? 1}: ${described(error)}` : described(error)
  );
  const place = placed
    ? positionOf(path.dirname(placed.file!), placed.file!, placed.line!, placed.column)
    : failure.manifest !== undefined
      ? positionOf(path.dirname(failure.manifest), failure.manifest, 1)
      : undefined;
  return {
    description: first ? described(first) : failure.error.split(/\r?\n/)[0],
    message: lines.length > 0 ? `The tests can't be listed:\n${lines.join("\n")}` : `The tests can't be listed: ${failure.error}`,
    place
  };
}

/** A module of a package and its tests, in the order they are written. */
export interface ModuleTests {
  module: string;
  tests: ListedTest[];
}

/**
 * `tests` by module, the modules in the order their first tests are listed, and each module's tests by where they are
 * written, the rows of a test marked `#cases` by their numbers.
 */
export function modulesOf(tests: ListedTest[]): ModuleTests[] {
  const byModule = new Map<string, ListedTest[]>();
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
export function rootId(root: string): string {
  return root;
}

/**
 * The ID of the test item of the module `module` of the package at `root`. VS Code refuses an ID with a NUL in it, which
 * it uses to join the IDs of an item's parents, so the parts are joined with `|`, which no path can hold.
 */
export function moduleId(root: string, module: string): string {
  return `${root}|module|${module}`;
}

/** The ID of the test item of the test whose full name is `name`, of the package at `root`, joined as `moduleId`'s. */
export function testId(root: string, name: string): string {
  return `${root}|test|${name}`;
}

/**
 * The tests a run of a whole script's or package's watch reports, by full name: those its `start` says a change reaches,
 * `impacted`, or, from a compiler without `--impacted` or when the tests didn't build, all of them, `all`; and of those,
 * with `included`, as a continuous run on a test or a file asks, only the ones it includes.
 */
export function reportedTests(impacted: string[] | undefined, all: string[], included?: (name: string) => boolean): string[] {
  return (impacted ?? all).filter((name) => included === undefined || included(name));
}

/** An item of a tree, such as a test item, as far as `isUnder` reads it. */
export interface Nested {
  readonly id: string;
  readonly parent: Nested | undefined;
}

/**
 * Whether `item` is one of the items whose IDs are `chosen`, or is under one, by its parents: as an item a run's request
 * includes is. It goes by IDs, which stay the same when the tests are listed again, not by the request's items, which
 * a listing replaces, so that a run asked for before a listing still includes the tests it lists.
 */
export function isUnder(item: Nested | undefined, chosen: ReadonlySet<string>): boolean {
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
export function vscodeTestId(controllerId: string, path: string[]): string {
  return [controllerId, ...path].join("\0");
}

/** What a run runs of a package: all its tests, a module's, or the tests named. */
export type Selection = { kind: "all" } | { kind: "module"; module: string } | { kind: "tests"; names: string[] };


/**
 * The arguments of `nanyx test` that run `selection` of `target`, a package's directory or a script, reporting as JSON,
 * with an `#io` test's files in memory when `filesInMemory`, as live mode runs tests, and recording which places each
 * test runs when `coverage` (see `testCoverage.ts`).
 */
export function runArguments(target: string, selection: Selection, filesInMemory = false, coverage = false): string[] {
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
export function runEnvironment(environment: NodeJS.ProcessEnv): NodeJS.ProcessEnv {
  return { ...environment, NANYX_SERVER: environment.NANYX_SERVER ?? "1" };
}

/**
 * The arguments of `nanyx test` that debug `selection` of `target`, as `runArguments` runs it, under a debugger that
 * listens on a port of 127.0.0.1 the system chooses, which `nanyx` writes to `portFile`.
 */
export function debugRunArguments(target: string, selection: Selection, portFile: string): string[] {
  return [...runArguments(target, selection), "--debug", "--dap-port", "0", "--dap-port-file", portFile];
}

/** Whether `text`, a file's, marks an entry point, as `@entry` does: a file with one is a program, debugged as one, though it has tests. */
export function hasEntry(text: string): boolean {
  return entryLine(text) !== undefined;
}

/**
 * Why a debug run of tests ended before its debugger listened, in a line: the first error its build reported, as
 * `diagnostics`, or else why `nanyx` wrote it wouldn't start, `refused`, or else the first line it wrote to its standard
 * error, `errors`.
 */
export function debugFailure(diagnostics: DiagnosticEvent[], refused: string | undefined, errors: string): string {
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
export function selectionOf(root: boolean, modules: ModuleTests[], chosenModules: string[], chosenTests: string[]): Selection {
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

/** How a test ended, for the editor: its state, why it failed, where, its stack, and what it printed. */
export interface Result {
  state: "passed" | "failed" | "errored";
  message?: string;
  /** What a failed `assert(a == b)` expected and what came back, which the Test Results peek shows as a diff. */
  diff?: { expected: string; actual: string };
  /** Where it failed: the program's code it crashed in, when the crash says. */
  place?: Place;
  stack: Frame[];
  output: string;
}

/** What `failure` expected and what came back, when it has both, as a failed `assert(a == b)` from compiler 0.73.0 does. */
function diffOf(failure: Failure | undefined): Result["diff"] {
  return typeof failure?.expected === "string" && typeof failure.actual === "string" ? { expected: failure.expected, actual: failure.actual } : undefined;
}

/** The text of `failure`: the message it has, or else what the test wrote, or else what kind of failure it was. */
function failureText(failure: Failure | undefined, errors: string | undefined): string {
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
export function resultOf(event: TestRunEvent): Result {
  const result = outcomeOf(event);
  return event.values != null && result.message !== undefined ? { ...result, message: `${event.values}\n${result.message}` } : result;
}

/** The result of the test `event`, whichever test it is. */
function outcomeOf(event: TestRunEvent): Result {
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
export function buildFailureMessage(diagnostics: DiagnosticEvent[]): string {
  const errors = diagnostics.filter((diagnostic) => diagnostic.severity === "error");
  const lines = errors.map((diagnostic) => {
    const where = diagnostic.file ? `${diagnostic.file}:${diagnostic.line}:${diagnostic.column}: ` : "";
    return `${where}error ${diagnostic.code}: ${diagnostic.headline}: ${diagnostic.message}`;
  });
  return lines.length > 0 ? `The tests can't be built:\n${lines.join("\n")}` : "The tests can't be built";
}

/** A place in a file, from 0 as the editor counts: the file's full path, its line and its character. */
export interface Position {
  path: string;
  line: number;
  character: number;
}

/**
 * Where `file`, `line` and `column`, a place the compiler wrote, is: the file from `root`, the package's directory or
 * a script's, unless it is a full path already; the line and column from 1, the column 1 where it has none.
 */
export function positionOf(root: string, file: string, line: number, column?: number): Position {
  const full = path.isAbsolute(file) ? file : path.join(root, file);
  return { path: full, line: Math.max(0, line - 1), character: Math.max(0, (column ?? 1) - 1) };
}

/**
 * Whether the tests of the package whose manifest is at `manifest` are listed, given the workspace's folders
 * (`folders`): not when a directory between its folder and it is hidden, as `.claude` or `.git` is, or is
 * `node_modules`. A repository's worktrees and tools' copies of packages are in such directories, and each would be
 * built to be listed.
 */
export function isListed(manifest: string, folders: string[]): boolean {
  const folder = folders.find((candidate) => isWithin(manifest, candidate));
  const relative = folder === undefined ? path.basename(manifest) : path.relative(folder, manifest);
  const directories = relative.split(/[\\/]/).slice(0, -1);
  return !directories.some((directory) => directory.startsWith(".") || directory === "node_modules");
}

/** Whether `file` is in the directory `directory`, at any depth. */
function isWithin(file: string, directory: string): boolean {
  const relative = path.relative(directory, file);
  return relative !== "" && !relative.startsWith("..") && !path.isAbsolute(relative);
}

/**
 * Which of `targets`, packages' directories and scripts, a change to `file` lists again: the script itself, or else the
 * package deepest in the tree whose directory holds it. None for a file in none of them.
 */
export function ownerOf(file: string, targets: string[]): string | undefined {
  if (targets.includes(file)) {
    return file;
  }
  return targets
    .filter((target) => isWithin(file, target))
    .sort((a, b) => b.length - a.length)[0];
}

/** `work` done for each of `items`, at most `limit` at once, in the order of `items`. */
export async function mapLimited<T, R>(items: T[], limit: number, work: (item: T) => Promise<R>): Promise<R[]> {
  const results: R[] = new Array(items.length);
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
export function liveTestLine(line: string): string | undefined {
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
