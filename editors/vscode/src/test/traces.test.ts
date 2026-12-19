import { test } from "node:test";
import * as assert from "node:assert/strict";
import * as path from "path";
import { listArguments, parseTraceLine, pinArguments, projectOf, replayArguments, stoppedAt, traceLabel, tracedFunctions, traceProjects } from "../traces";
import { testHits } from "../dbgValues";
import { parseLine, TestRunEvent } from "../tests";

const root = path.join("/work", "app");
const tracePath = (name: string) => path.join(root, ".nanyx", "traces", "shapes", "measure", name);

const line = (fields: object) => JSON.stringify(fields);
const listing = [
  line({ module: "shapes", name: "measure", function: "shapes.measure", path: tracePath("20261128T120100000.nyxtrace"), madeAt: "2026-11-28T12:01:00.0000000+00:00", pinned: false, start: { kind: "request", method: "GET", path: "/area" } }),
  line({ module: "shapes", name: "measure", function: "shapes.measure", path: tracePath("20261128T120500000.pinned.nyxtrace"), madeAt: "2026-11-28T12:05:00.0000000+00:00", pinned: true, start: { kind: "request", method: "POST", path: "/area" } }),
  line({ module: "geometry", name: "adds points", function: "geometry.`adds points`", path: path.join(root, ".nanyx", "traces", "geometry", "adds points", "a.nyxtrace"), madeAt: "2026-11-28T12:02:00.0000000+00:00", pinned: false, start: { kind: "test", name: "geometry.`adds points`" } }),
  "",
  "not json"
];

test("a listing's traces are grouped by function, each function's newest first", () => {
  const functions = tracedFunctions(listing);
  assert.deepEqual(functions.map((traced) => traced.function), ["shapes.measure", "geometry.`adds points`"]);
  assert.deepEqual(functions[0].traces.map((trace) => trace.start), [
    { kind: "request", method: "POST", path: "/area" },
    { kind: "request", method: "GET", path: "/area" }
  ]);
  assert.equal(functions[0].traces[0].pinned, true);
  assert.equal(parseTraceLine("{\"function\": \"f\"}"), undefined);
});

test("the same function's traces in two projects are listed apart, and a trace listed twice once", () => {
  const other = path.join("/work", "examples", "shop");
  const elsewhere = line({ module: "shapes", name: "measure", function: "shapes.measure", path: path.join(other, ".nanyx", "traces", "shapes", "measure", "b.nyxtrace"), madeAt: "2026-11-28T12:09:00.0000000+00:00", pinned: false, start: { kind: "test", name: "shapes.measure" } });
  const functions = tracedFunctions([...listing, elsewhere, listing[0]]);
  assert.deepEqual(
    functions.map((traced) => [traced.project, traced.function, traced.traces.length]),
    [
      [root, "shapes.measure", 2],
      [root, "geometry.`adds points`", 1],
      [other, "shapes.measure", 1]
    ]
  );
});

test("traces are listed from the project of each, at any depth, but not from a hidden directory's", () => {
  const workspace = path.join("/work");
  const nested = path.join(workspace, "examples", "shop");
  const traceIn = (project: string, name: string) => path.join(project, ".nanyx", "traces", "shop", "pays", name);
  const worktree = path.join(workspace, ".claude", "worktrees", "a");
  assert.deepEqual(
    traceProjects([traceIn(nested, "a.nyxtrace"), traceIn(workspace, "b.nyxtrace"), traceIn(nested, "c.nyxtrace"), traceIn(worktree, "d.nyxtrace")], [workspace]),
    [nested, workspace]
  );
});

test("a trace is listed by what made it and when", () => {
  const [traced] = tracedFunctions(listing);
  assert.equal(traceLabel(traced.traces[0], () => "noon"), "POST /area, noon");
  assert.equal(traceLabel(tracedFunctions(listing)[1].traces[0], () => "noon"), "test run, noon");
});

test("picking a trace replays it in its project, and pinning and unpinning name it", () => {
  const trace = tracePath("20261128T120100000.nyxtrace");
  assert.deepEqual(listArguments(), ["traces", "list", "--format", "json"]);
  assert.deepEqual(replayArguments(trace), ["traces", "replay", trace, "--format", "json"]);
  assert.deepEqual(pinArguments(trace, true), ["traces", "pin", trace]);
  assert.deepEqual(pinArguments(trace, false), ["traces", "unpin", trace]);
  assert.equal(projectOf(trace), root);
});

/** A replay's `test` event, as `nanyx traces replay --format json` writes it. */
const replayed = (failure: object | undefined) =>
  parseLine(
    line({
      type: "test",
      name: "checks.greets",
      module: "checks",
      test: "greets",
      file: "checks.nyx",
      line: 11,
      column: 1,
      io: true,
      crashes: null,
      outcome: failure ? "failed" : "passed",
      ...(failure ? { failure } : {}),
      dbg: [{ file: "checks.nyx", line: 12, column: 7, value: "#some(\"Ada\")", kind: "value" }]
    })
  ) as TestRunEvent;

test("a replay that stopped at a call its trace doesn't have is marked at the innermost line of the project's code", () => {
  const event = replayed({
    kind: "diverged",
    message: "the program called 'fd_prestat_get' as its call 3, but the recorded run had ended",
    stack: [{ function: "openAt", file: "preview1.system.files.nyx", line: 88 }, { function: "read", file: "file.nyx", line: 17 }, { function: "greets", file: "checks.nyx", line: 14 }]
  });
  const inProject = (file: string) => file === path.join(root, "checks.nyx");
  assert.deepEqual(stoppedAt(event, root, inProject), {
    file: path.join(root, "checks.nyx"),
    line: 14,
    message: "the program called 'fd_prestat_get' as its call 3, but the recorded run had ended"
  });
  // A failed assert, or a pass, isn't a stop at a call.
  assert.equal(stoppedAt(replayed({ kind: "crashed", message: "assert", stack: [{ function: "greets", file: "checks.nyx", line: 14 }] }), root, inProject), undefined);
  assert.equal(stoppedAt(replayed(undefined), root, inProject), undefined);
});

test("a replay's values are shown as values, at their lines in the project", () => {
  const event = replayed(undefined);
  assert.deepEqual(testHits(root, event.dbg ?? []), [{ file: path.join(root, "checks.nyx"), line: 12, column: 7, value: "#some(\"Ada\")", kind: "value" }]);
});
