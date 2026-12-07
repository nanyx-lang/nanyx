import { test } from "node:test";
import * as assert from "node:assert/strict";
import * as path from "path";
import {
  heldBackBy,
  isOn,
  liveArguments,
  liveTestArguments,
  migratedSettings,
  packageDirectoryOf,
  rowsOf,
  showRow,
  targetOf,
  taskName,
  testsOn,
  testsSubjectOf,
  watchMark
} from "../live";

const printing = { entry: "statements" as const, contexts: ["Console"] };
const fetching = { entry: "statements" as const, contexts: ["Console", "Http", "Env"] };

test("a file's package is the nearest directory with a manifest, and a file in none has none", () => {
  const tree: Record<string, string[]> = {
    [path.join("/work", "app", "src")]: ["main.nyx"],
    [path.join("/work", "app")]: ["app.nyxp", "src"],
    ["/work"]: ["app"]
  };
  const list = (directory: string) => tree[directory] ?? [];
  assert.equal(packageDirectoryOf(path.join("/work", "app", "src", "main.nyx"), list), path.join("/work", "app"));
  assert.equal(packageDirectoryOf(path.join("/work", "script.nyx"), list), undefined);
});

test("a save re-runs the file's package, or the file as a script", () => {
  assert.deepEqual(targetOf("/work/app/src/a.nyx", "/work/app"), {
    key: "/work/app",
    target: "/work/app",
    directory: "/work/app",
    name: "app",
    kind: "package"
  });
  assert.equal(targetOf("/work/tool.nyx", undefined).kind, "script");
});

test("live mode is on only where it was started, even for an entry point that only prints", () => {
  assert.equal(isOn(printing, undefined), false);
  assert.equal(isOn(printing, false), false);
  assert.equal(isOn(printing, true), true);
  assert.equal(isOn(fetching, undefined), false);
  assert.equal(isOn(fetching, true), true);
  assert.equal(isOn({ entry: null, contexts: [] }, true), false);
  assert.equal(isOn(undefined, true), false);
});

test("live mode's task watches, writes each run's dbgs to a file and keeps its files in memory", () => {
  assert.deepEqual(liveArguments("/work/tool.nyx", "/tmp/hits.jsonl"), ["run", "--watch", "--dbg-to", "/tmp/hits.jsonl", "--files-in-memory", "/work/tool.nyx"]);
});

test("the task of a file's tests watches them, as JSON, each stopped after the time limit", () => {
  assert.deepEqual(liveTestArguments("/work/app/src/geometry.nyx", 10), [
    "test",
    "--watch",
    "--format",
    "json",
    "--files-in-memory",
    "--timeout",
    "10",
    "/work/app/src/geometry.nyx"
  ]);
});

test("the task of a file's tests records coverage when asked", () => {
  assert.deepEqual(liveTestArguments("/work/app/src/geometry.nyx", 10, true), [
    "test",
    "--watch",
    "--format",
    "json",
    "--files-in-memory",
    "--coverage",
    "--timeout",
    "10",
    "/work/app/src/geometry.nyx"
  ]);
});

test("live mode's tasks are named for their script or package, or for the file whose tests they run", () => {
  const target = targetOf("/work/app/src/geometry.nyx", "/work/app");
  assert.equal(taskName(target), "Nanyx live: app");
  assert.equal(taskName(target, "/work/app/src/geometry.nyx"), "Nanyx live tests: geometry.nyx");
});

test("a watch's lines say when each run starts and ends", () => {
  assert.deepEqual(watchMark("[watch] Run 1: started (Ctrl+C to stop)"), { number: 1, ended: false });
  assert.deepEqual(watchMark("[watch] Run 12: src/main.nyx changed (Ctrl+C to stop)"), { number: 12, ended: false });
  assert.deepEqual(watchMark("[watch] Run 2 ended in 0.31 s, with exit code 0: waiting for a change"), { number: 2, ended: true });
  assert.deepEqual(watchMark("[watch] Run 3 stopped after 1.20 s"), { number: 3, ended: true });
  assert.equal(watchMark("error NYX0001: [watch] Run 1: not a mark"), undefined);
});

test("a live run that shows every value asks nanyx run for them", () => {
  assert.deepEqual(liveArguments("/work/tool.nyx", "/tmp/hits.jsonl", "every"), [
    "run",
    "--watch",
    "--dbg-to",
    "/tmp/hits.jsonl",
    "--show-values",
    "--files-in-memory",
    "/work/tool.nyx"
  ]);
});

test("the sidebar says what a live run shows, which its row switches", () => {
  const target = targetOf("/work/tool.nyx", undefined);
  assert.equal(rowsOf(target, printing, true)[1].label, "Shows dbg values");
  assert.deepEqual(rowsOf(target, printing, true, undefined, false, "every")[1], showRow("every"));
  assert.equal(showRow("every").label, "Shows every value");
});

test("the contexts beyond Console, Async and FileSystem are those a live run uses for real", () => {
  assert.deepEqual(heldBackBy(fetching), ["Http", "Env"]);
  assert.deepEqual(heldBackBy({ entry: "statements", contexts: ["Async", "FileSystem"] }), []);
});

test("the sidebar says whether it is on, what the entry point needs, that files are in memory and input empty, and what runs for real", () => {
  const target = targetOf("/work/tool.nyx", undefined);
  const printingRows = rowsOf(target, printing, true).map((row) => row.label);
  assert.deepEqual(printingRows, ["Live run is on", "Shows dbg values", "Needs", "Files are in memory", "Input is empty"]);
  const off = rowsOf(target, fetching, false);
  assert.equal(off[0].label, "Live run is off");
  assert.deepEqual(off[off.length - 1], {
    label: "Runs for real",
    description: "Http, Env",
    tooltip: "Started, a live run uses Http, Env for real, as in a terminal, on every save."
  });
  assert.equal(rowsOf(target, fetching, true).at(-1)?.label, "Runs for real");
  assert.equal(rowsOf(target, { entry: null, contexts: [] }, false)[0].label, "No entry point or tests");
});


test("a file's tests re-run on a save only where live mode was started", () => {
  assert.equal(testsOn({ count: 2, io: 0 }, undefined), false);
  assert.equal(testsOn({ count: 2, io: 1 }, true), true);
  assert.equal(testsOn({ count: 2, io: 1 }, false), false);
  assert.equal(testsOn({ count: 0, io: 0 }, true), false);
  assert.equal(testsOn(undefined, true), false);
});

test("the sidebar says how many tests the file has, how their last run went, and that #io tests' files are in memory", () => {
  const target = targetOf("/work/app/src/geometry.nyx", "/work/app");
  const rows = rowsOf(target, { entry: null, contexts: [] }, false, { count: 3, io: 1, last: { passed: 2, failed: 1 } }, true);
  assert.deepEqual(
    rows.map((row) => [row.label, row.description]),
    [
      ["Live tests are on", "app"],
      ["Tests", "3 in this file, last run: 2 passed, 1 failed"],
      ["Files are in memory", "for 1 #io test too"]
    ]
  );
  assert.equal(rowsOf(target, { entry: null, contexts: [] }, false, { count: 3, io: 0 }, false)[0].label, "Live tests are off");
});

test("the sidebar says the tests are the package's when a save re-runs those its change reaches", () => {
  const target = targetOf("/work/app/src/geometry.nyx", "/work/app");
  const rows = rowsOf(target, { entry: null, contexts: [] }, false, { count: 22, io: 0, last: { passed: 3, failed: 0 }, wholeTarget: true }, true);
  assert.deepEqual(rows[1].description, "22 in this package, last run: 3 passed, 0 failed");
  assert.match(rows[1].tooltip ?? "", /nanyx test --impacted/);
});

test("the task of a package's tests runs the whole package's, the tests a change reaches, and an older compiler's a file's", () => {
  const target = targetOf("/work/app/src/geometry.nyx", "/work/app");
  assert.equal(testsSubjectOf(target, "/work/app/src/geometry.nyx", true), "/work/app");
  assert.equal(testsSubjectOf(target, "/work/app/src/geometry.nyx", false), "/work/app/src/geometry.nyx");
  assert.deepEqual(liveTestArguments("/work/app", 10, true, true), [
    "test",
    "--watch",
    "--format",
    "json",
    "--files-in-memory",
    "--impacted",
    "--timeout",
    "10",
    "/work/app"
  ]);
  assert.equal(taskName(target, "/work/app"), "Nanyx live tests: app");
});

test("a file with an entry point and tests has a row for each switch, each on or off by itself", () => {
  const target = targetOf("/work/app/src/main.nyx", "/work/app");
  const tests = { count: 2, io: 0, wholeTarget: true };
  const labels = (runOn: boolean, testsAreOn: boolean) =>
    rowsOf(target, printing, runOn, tests, testsAreOn).map((row) => row.label).filter((label) => label.startsWith("Live "));
  assert.deepEqual(labels(true, false), ["Live run is on", "Live tests are off"]);
  assert.deepEqual(labels(false, true), ["Live run is off", "Live tests are on"]);
});

test("an older extension's one switch for both becomes both switches, and what is kept of each stays", () => {
  assert.deepEqual(migratedSettings({ "/work/app": true }, {}, {}), { run: { "/work/app": true }, tests: { "/work/app": true } });
  assert.deepEqual(migratedSettings({ "/work/app": true }, { "/work/tool.nyx": true }, {}), {
    run: { "/work/app": true, "/work/tool.nyx": true },
    tests: { "/work/app": true }
  });
  assert.deepEqual(migratedSettings(undefined, { "/work/tool.nyx": true }, {}), { run: { "/work/tool.nyx": true }, tests: {} });
});
