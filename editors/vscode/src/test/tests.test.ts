import { test } from "node:test";
import * as assert from "node:assert/strict";
import * as path from "path";
import {
  buildFailureMessage,
  caseTestOf,
  chosenNames,
  debugFailure,
  debugRunArguments,
  DiagnosticEvent,
  failureShownAs,
  hasEntry,
  isListed,
  isRow,
  isUnder,
  mapLimited,
  ownerOf,
  LineSplitter,
  ListedTest,
  moduleId,
  modulesOf,
  parseLine,
  positionOf,
  reportedTests,
  resultOf,
  rootId,
  rowLabel,
  runArguments,
  runEnvironment,
  selectionOf,
  testId,
  TestRunEvent,
  liveTestLine,
  vscodeTestId
} from "../tests";

// Lines as `nanyx test --format json` writes them.
const listed = (name: string, module: string, own: string, line: number, extra: object = {}) =>
  JSON.stringify({ type: "test", name, module, test: own, file: "src/geometry.nyx", line, column: 1, io: false, crashes: null, ...extra });

/** The test a line of `nanyx test --format json` names. */
const testOf = (line: string): ListedTest => parseLine(line) as ListedTest;

test("a line that is an object of a known type is an event, and any other line is none", () => {
  assert.equal(parseLine('{"type":"summary","built":true,"passed":1,"failed":0}')?.type, "summary");
  assert.equal(parseLine(""), undefined);
  assert.equal(parseLine("Running 2 tests"), undefined);
  assert.equal(parseLine('{"type":"other"}'), undefined);
  assert.equal(parseLine("{not json"), undefined);
});

test("a seed is kept as it is written, though a JavaScript number can't hold it exactly", () => {
  const start = parseLine('{"type":"start","name":"geo.nyx","tests":2,"seed":2498087690890199580,"deferredErrors":0}');
  assert.equal(start?.type === "start" && start.seed, "2498087690890199580");
});

test("output that arrives in pieces is split into whole lines", () => {
  const splitter = new LineSplitter();
  assert.deepEqual(splitter.push('{"a":1}\n{"b"'), ['{"a":1}']);
  assert.deepEqual(splitter.push(':2}\r\n{"c":3}'), ['{"b":2}']);
  assert.deepEqual(splitter.end(), ['{"c":3}']);
  assert.deepEqual(splitter.end(), []);
});


test("the IDs of a package, its module and its test differ, and none has a NUL, which VS Code refuses", () => {
  const root = "d:\\playground\\cart-tests";
  const ids = [rootId(root), moduleId(root, "pricing.tests"), testId(root, "pricing.tests.`adds up`")];
  assert.equal(new Set(ids).size, 3);
  assert.ok(ids.every((id) => !id.includes("\0")));
});

test("tests are grouped by module, in the order modules are first listed, each by where its tests are written", () => {
  const tests = [
    listed("shapes.squares", "shapes", "squares", 4),
    listed("geometry.`adds twice`", "geometry", "adds twice", 11),
    listed("geometry.adds", "geometry", "adds", 6)
  ].map(testOf);
  assert.deepEqual(
    modulesOf(tests).map((m) => [m.module, m.tests.map((t) => t.test)]),
    [["shapes", ["squares"]], ["geometry", ["adds", "adds twice"]]]
  );
});

test("a run of all of a package's tests, of a module's, or of tests by name has the arguments for it", () => {
  assert.deepEqual(runArguments("/p", { kind: "all" }), ["test", "/p", "--format", "json"]);
  assert.deepEqual(runArguments("/p", { kind: "module", module: "geometry" }), ["test", "/p", "--format", "json", "--module", "geometry"]);
  assert.deepEqual(runArguments("/p", { kind: "tests", names: ["geometry.adds", "shapes.squares"] }), [
    "test", "/p", "--format", "json", "--test", "geometry.adds\nshapes.squares"
  ]);
  assert.deepEqual(runArguments("/p", { kind: "all" }, true), ["test", "/p", "--format", "json", "--files-in-memory"]);
  assert.deepEqual(runArguments("/p", { kind: "all" }, false, true), ["test", "/p", "--format", "json", "--coverage"]);
});

test("a run's coverage points are an event, and a test's coverage and where it failed are read with it", () => {
  const points = parseLine('{"type":"points","files":[{"file":"src/geometry.nyx","points":[[3,3,3,9],[4,5,6,2]]}]}');
  assert.deepEqual(points, { type: "points", files: [{ file: "src/geometry.nyx", points: [[3, 3, 3, 9], [4, 5, 6, 2]] }] });
  assert.equal(parseLine('{"type":"points"}'), undefined);
  const failed = parseLine(
    listed("geometry.adds", "geometry", "adds", 6, { outcome: "failed", covered: { "src/geometry.nyx": [0, 1] }, failedAt: { file: "src/geometry.nyx", line: 7, column: 3 } })
  ) as TestRunEvent;
  assert.deepEqual(failed.covered, { "src/geometry.nyx": [0, 1] });
  assert.deepEqual(failed.failedAt, { file: "src/geometry.nyx", line: 7, column: 3 });
});

test("a run's carried coverage is an event, and a start says which tests a change reaches", () => {
  const coverage = parseLine('{"type":"coverage","tests":[{"name":"geometry.adds","outcome":"passed","covered":{"src/geometry.nyx":[0]}}]}');
  assert.equal(coverage?.type, "coverage");
  assert.equal(parseLine('{"type":"coverage"}'), undefined);
  const start = parseLine('{"type":"start","name":"p","tests":1,"seed":7,"deferredErrors":0,"impacted":["geometry.adds"],"notImpacted":3}');
  assert.deepEqual(start, { type: "start", name: "p", tests: 1, seed: "7", deferredErrors: 0, impacted: ["geometry.adds"], notImpacted: 3 });
});

test("what is chosen becomes a run of all tests, one module's, or tests by name", () => {
  const modules = modulesOf([listed("geometry.adds", "geometry", "adds", 6), listed("shapes.squares", "shapes", "squares", 4)].map(testOf));
  assert.deepEqual(selectionOf(true, modules, [], []), { kind: "all" });
  assert.deepEqual(selectionOf(false, modules, ["geometry"], []), { kind: "module", module: "geometry" });
  assert.deepEqual(selectionOf(false, modules, [], ["shapes.squares"]), { kind: "tests", names: ["shapes.squares"] });
  assert.deepEqual(selectionOf(false, modules, ["geometry"], ["shapes.squares"]), { kind: "tests", names: ["shapes.squares", "geometry.adds"] });
});

const rowOf = (row: number, values: string) =>
  listed(`geometry.\`doubles each\` [${row}]`, "geometry", "doubles each", 9, { row, values });

test("the rows of a test marked #cases are listed by their numbers, and each names its test, which another test doesn't", () => {
  const tests = [rowOf(2, "(input = 21, expected = 42)"), rowOf(1, "(input = 1, expected = 2)"), listed("geometry.adds", "geometry", "adds", 6)].map(testOf);
  const [module] = modulesOf(tests);
  assert.deepEqual(module.tests.map((t) => [t.name, t.row, t.values]), [
    ["geometry.adds", undefined, undefined],
    ["geometry.`doubles each` [1]", 1, "(input = 1, expected = 2)"],
    ["geometry.`doubles each` [2]", 2, "(input = 21, expected = 42)"]
  ]);
  assert.deepEqual(module.tests.map(caseTestOf), ["geometry.adds", "geometry.`doubles each`", "geometry.`doubles each`"]);
  assert.equal(rowLabel(2), "[2]");
});

test("choosing a test marked #cases chooses every row, and choosing a row chooses it alone", () => {
  const tests = [rowOf(1, "(a = 1)"), rowOf(2, "(a = 2)"), listed("geometry.adds", "geometry", "adds", 6)].map(testOf);
  assert.deepEqual(chosenNames(tests, (name) => name === "geometry.`doubles each`"), ["geometry.`doubles each` [1]", "geometry.`doubles each` [2]"]);
  assert.deepEqual(chosenNames(tests, (name) => name === "geometry.`doubles each` [2]"), ["geometry.`doubles each` [2]"]);
  assert.deepEqual(chosenNames(tests, (name) => name === "geometry.adds"), ["geometry.adds"]);
});

const ran = (extra: Partial<TestRunEvent>): TestRunEvent =>
  ({ type: "test", name: "geometry.halves", module: "geometry", test: "halves", file: "src/geometry.nyx", line: 11, column: 1, io: false, crashes: null, output: "halving", errors: "", ...extra }) as TestRunEvent;

test("a test that passed passes, with what it printed", () => {
  assert.deepEqual(resultOf(ran({ outcome: "passed" })), { state: "passed", stack: [], output: "halving" });
});

test("a test that crashed fails with the crash's message, place and stack", () => {
  const result = resultOf(
    ran({
      outcome: "failed",
      failure: {
        kind: "crashed",
        message: "src/geometry.nyx:13:3: assert(double(3) == 5)\n  double(3) = 6\n",
        place: { file: "src/geometry.nyx", line: 13, column: 3 },
        stack: [{ function: "geometry_halves", file: "src/geometry.nyx", line: 13 }]
      }
    })
  );
  assert.equal(result.state, "failed");
  assert.equal(result.message, "src/geometry.nyx:13:3: assert(double(3) == 5)\n  double(3) = 6\n");
  assert.deepEqual(result.place, { file: "src/geometry.nyx", line: 13, column: 3 });
  assert.equal(result.stack.length, 1);
  assert.equal(result.output, "halving");
});

test("a row that fails says its values before why", () => {
  const result = resultOf(ran({ row: 2, values: "(input = 2, expected = 5)", outcome: "failed", failure: { kind: "crashed", message: "assert(double(input) == expected)" } }));
  assert.equal(result.message, "(input = 2, expected = 5)\nassert(double(input) == expected)");
  assert.equal(resultOf(ran({ row: 1, values: "(input = 1, expected = 2)", outcome: "passed" })).message, undefined);
});

test("a failure with no message says what it wrote, or what kind it was", () => {
  assert.equal(resultOf(ran({ outcome: "failed", failure: { kind: "trapped" }, errors: "it wrote this" })).message, "it wrote this");
  assert.equal(resultOf(ran({ outcome: "failed", failure: { kind: "stackOverflow", function: "spin" } })).message, "It ran out of stack in 'spin'");
});

test("a timeout, a test that didn't crash and one that crashed otherwise each say so", () => {
  assert.match(resultOf(ran({ outcome: "timedOut", timeoutSeconds: 0.2 })).message ?? "", /longer than 0.2 seconds/);
  assert.equal(resultOf(ran({ outcome: "didNotCrash" })).message, "It finished, and was expected to crash");
  const otherwise = resultOf(ran({ outcome: "crashedOtherwise", expected: "too big", failure: { kind: "crashed", message: "boom" } }));
  assert.equal(otherwise.message, 'It was expected to crash with a message that contains "too big", and crashed with another:\nboom');
});

test("a build that fails says so with its errors, each with where it is", () => {
  const message = buildFailureMessage([
    { type: "diagnostic", code: "NYX0001", severity: "error", headline: "Syntax error", message: "Expected an expression", file: "src/broken.nyx", line: 5, column: 14, deferred: false },
    { type: "diagnostic", code: "W", severity: "warning", headline: "h", message: "m", deferred: false }
  ]);
  assert.equal(message, "The tests can't be built:\nsrc/broken.nyx:5:14: error NYX0001: Syntax error: Expected an expression");
});

test("a place from the package's root is in its directory, counted from 0, and a full path stays as it is", () => {
  assert.deepEqual(positionOf("/work/app", "src/geometry.nyx", 13, 3), { path: path.join("/work/app", "src/geometry.nyx"), line: 12, character: 2 });
  assert.deepEqual(positionOf("/work/app", "/elsewhere/x.nyx", 1), { path: "/elsewhere/x.nyx", line: 0, character: 0 });
});

test("a package in a hidden directory or node_modules isn't listed, wherever its workspace folder is", () => {
  const folder = path.join(path.sep, "repo");
  assert.equal(isListed(path.join(folder, "packages", "acme", "acme.nyxp"), [folder]), true);
  assert.equal(isListed(path.join(folder, ".claude", "worktrees", "a", "packages", "acme", "acme.nyxp"), [folder]), false);
  assert.equal(isListed(path.join(folder, "web", "node_modules", "x", "x.nyxp"), [folder]), false);
  // The folder itself may be in a hidden directory: only what is below it counts.
  const hidden = path.join(path.sep, "home", ".work", "repo");
  assert.equal(isListed(path.join(hidden, "acme.nyxp"), [hidden]), true);
});

test("a changed file lists again the package deepest in the tree that holds it, or the script it is", () => {
  const outer = path.join(path.sep, "repo");
  const inner = path.join(outer, "examples", "greeter");
  const script = path.join(path.sep, "scratch", "a.nyx");
  const targets = [outer, inner, script];
  assert.equal(ownerOf(path.join(inner, "src", "main.nyx"), targets), inner);
  assert.equal(ownerOf(path.join(outer, "src", "main.nyx"), targets), outer);
  assert.equal(ownerOf(script, targets), script);
  assert.equal(ownerOf(path.join(path.sep, "elsewhere", "b.nyx"), targets), undefined);
});

test("mapLimited runs at most its limit at once, and keeps the items' order", async () => {
  let running = 0;
  let most = 0;
  const results = await mapLimited([5, 1, 3, 2, 4], 2, async (n) => {
    running++;
    most = Math.max(most, running);
    await new Promise((resolve) => setTimeout(resolve, n));
    running--;
    return n * 10;
  });
  assert.deepEqual(results, [50, 10, 30, 20, 40]);
  assert.equal(most, 2);
});

test("failureShownAs describes a failed listing by its first error, and opens the manifest at it", () => {
  const manifest = path.resolve("pkg", "bad.nyxp");
  const shown = failureShownAs({
    error: `${manifest}:2:19: error NYX0054: The host 'nanyx.console' is now 'nanyx.cli.host'`,
    manifest,
    errors: [
      { code: "NYX0054", message: "The host 'nanyx.console' is now 'nanyx.cli.host'", file: manifest, line: 2, column: 19 },
      { code: "NYX0029", message: "Another", file: manifest, line: 3, column: 1 }
    ]
  });
  assert.equal(shown.description, "error NYX0054: The host 'nanyx.console' is now 'nanyx.cli.host'");
  assert.equal(
    shown.message,
    `The tests can't be listed:\n${manifest}:2:19: error NYX0054: The host 'nanyx.console' is now 'nanyx.cli.host'\n${manifest}:3:1: error NYX0029: Another`
  );
  assert.deepEqual(shown.place, { path: manifest, line: 1, character: 18 });
});

test("failureShownAs falls back to the reason, and the manifest's top, when no error has a place", () => {
  const manifest = path.resolve("pkg", "bad.nyxp");
  const shown = failureShownAs({ error: "The lockfile can't be read\nmore", manifest, errors: [] });
  assert.equal(shown.description, "The lockfile can't be read");
  assert.equal(shown.message, "The tests can't be listed: The lockfile can't be read\nmore");
  assert.deepEqual(shown.place, { path: manifest, line: 0, character: 0 });
  assert.equal(failureShownAs({ error: "No manifest", errors: [] }).place, undefined);
});

test("debugRunArguments debugs what runArguments runs, on a port written to the port file", () => {
  assert.deepEqual(debugRunArguments("/pkg", { kind: "tests", names: ["prices.adds"] }, "/tmp/p.port"), [
    "test",
    "/pkg",
    "--format",
    "json",
    "--test",
    "prices.adds",
    "--debug",
    "--dap-port",
    "0",
    "--dap-port-file",
    "/tmp/p.port"
  ]);
});

test("hasEntry finds a def marked @entry, and only that", () => {
  assert.equal(hasEntry("module main\n\n@entry\ndef main = {\n}\n"), true);
  assert.equal(hasEntry("@test\ndef `adds` = {\n  -- @entry\n}\n"), false);
});

test("debugFailure says why a debug run didn't start: the first error, else the refusal, else what nanyx wrote", () => {
  const error: DiagnosticEvent = { type: "diagnostic", severity: "error", code: "NYX0201", headline: "Type mismatch", message: "int isn't string", deferred: false };
  assert.equal(debugFailure([error], "ignored", ""), "error NYX0201: Type mismatch: int isn't string");
  assert.equal(debugFailure([], "NYX0045: nothing to run", ""), "NYX0045: nothing to run");
  assert.equal(debugFailure([], undefined, "\nerror: --test names x\nmore"), "error: --test names x");
  assert.equal(debugFailure([], undefined, ""), "nanyx ended before the debugger started");
});

test("live mode's terminal shows a test run's events as a person reads them", () => {
  assert.equal(liveTestLine('{"type":"start","name":"app","tests":2,"seed":1,"deferredErrors":0}'), "Running 2 tests in app");
  assert.equal(liveTestLine('{"type":"summary","built":true,"passed":1,"failed":1}'), "1 passed, 1 failed");
  assert.equal(liveTestLine('{"type":"summary","built":false,"passed":0,"failed":0}'), "The tests didn't build");
  assert.equal(
    liveTestLine('{"type":"diagnostic","code":"NYX0001","severity":"error","headline":"Unexpected token","message":"","file":"src/a.nyx","line":3,"column":5,"deferred":false}'),
    "src/a.nyx:3:5: error NYX0001: Unexpected token"
  );
  assert.equal(liveTestLine(""), undefined);
  assert.equal(liveTestLine("not json"), "not json");
});

test("a failed assert(a == b) shows what was expected and what came back as a diff", () => {
  const message = 'src/clock.nyx:5:3: assert(clock(5) == "0:05")\n  expected: "0:05"\n  actual:   "00:05"\n              ^\n';
  const result = resultOf(ran({ outcome: "failed", failure: { kind: "crashed", message, expected: '"0:05"', actual: '"00:05"' } }));
  assert.equal(result.message, message);
  assert.deepEqual(result.diff, { expected: '"0:05"', actual: '"00:05"' });
});

test("a failure without expected and actual, as from compiler 0.72.0 or another comparison, has no diff", () => {
  const result = resultOf(ran({ outcome: "failed", failure: { kind: "crashed", message: "src/a.nyx:2:1: assert(n < 2)\n  n = 3\n" } }));
  assert.equal(result.diff, undefined);
});

test("a whole package's run reports the tests a change reaches, all of them from an older compiler, and of those a continuous run's", () => {
  const all = ["geometry.adds", "geometry.scales", "shapes.squares"];
  assert.deepEqual(reportedTests(["geometry.scales", "shapes.squares"], all), ["geometry.scales", "shapes.squares"]);
  assert.deepEqual(reportedTests(undefined, all), all);
  // A continuous run on the geometry module reports what the change reaches of it, and not shapes', though that runs.
  const geometry = (name: string) => name.startsWith("geometry.");
  assert.deepEqual(reportedTests(["geometry.scales", "shapes.squares"], all, geometry), ["geometry.scales"]);
  assert.deepEqual(reportedTests([], all, geometry), []);
});

test("VS Code's own ID of a test item is the controller's and the item's path, each after a NUL", () => {
  assert.equal(vscodeTestId("nanyx", ["/work/app"]), "nanyx\0/work/app");
  assert.equal(vscodeTestId("nanyx", ["/work/app", "/work/app|module|geometry"]), "nanyx\0/work/app\0/work/app|module|geometry");
});

test("a test a language server lists with a null row and values is an ordinary test, not a row", () => {
  // As `nanyx/tests` wrote an ordinary test before 0.80.0: `"row": null`, which made a `[null]` child under it.
  const ordinary = JSON.parse('{"name":"game.`moves`","module":"game","test":"moves","file":"/p/src/game.nyx","line":3,"column":1,"io":false,"crashes":null,"row":null,"values":null}') as ListedTest;
  assert.equal(isRow(ordinary), false);
  assert.equal(caseTestOf(ordinary), "game.`moves`");
  assert.deepEqual(chosenNames([ordinary], (name) => name === "game.`moves`"), ["game.`moves`"]);
  const event = { ...ordinary, type: "test" as const, outcome: "failed" as const, failure: { kind: "crashed", message: "boom" } };
  assert.equal(resultOf(event).message, "boom");
  const row = testOf(listed("geometry.`doubles each` [2]", "geometry", "doubles each", 9, { row: 2, values: "(input = 2)" }));
  assert.equal(isRow(row), true);
});

test("a continuous run includes a test by the IDs of what it asked for, among the items as they are listed now", () => {
  const root = { id: "/work/app", parent: undefined };
  const geometry = { id: "/work/app|module|geometry", parent: root };
  const adds = { id: "/work/app|test|geometry.adds", parent: geometry };
  const row = { id: "/work/app|test|geometry.scales [1]", parent: { id: "/work/app|test|geometry.scales", parent: geometry } };
  assert.equal(isUnder(adds, new Set([root.id])), true);
  assert.equal(isUnder(row, new Set([geometry.id])), true);
  assert.equal(isUnder(adds, new Set([adds.id])), true);
  assert.equal(isUnder(adds, new Set(["/work/app|module|shapes"])), false);
  assert.equal(isUnder(undefined, new Set([root.id])), false);
});

test("a run of tests asks for the compile server, unless the user has said otherwise", () => {
  assert.deepEqual(runEnvironment({ PATH: "/bin" }), { PATH: "/bin", NANYX_SERVER: "1" });
  assert.deepEqual(runEnvironment({ NANYX_SERVER: "0" }), { NANYX_SERVER: "0" });
});
