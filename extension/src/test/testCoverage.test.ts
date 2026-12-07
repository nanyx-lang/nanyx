import { test } from "node:test";
import * as assert from "node:assert/strict";
import * as path from "path";
import { CoverageModel, innermostPoints, PointRange, shiftedLine, shiftedMarks } from "../testCoverage";
import { PointsEvent, TestRunEvent } from "../tests";

const root = path.resolve("/work/app");
const file = path.join(root, "src/shapes.nyx");

/**
 * The points of `src/shapes.nyx`, as `nanyx test --coverage` lists them, from 1: a `match` from line 4 to 6, with an
 * arm on each of lines 5 and 6, and an `if` on line 10 whose branches are on that line.
 */
const points: PointsEvent = {
  type: "points",
  files: [
    {
      file: "src/shapes.nyx",
      points: [
        [4, 3, 6, 18],
        [5, 12, 5, 18],
        [6, 12, 6, 18],
        [10, 3, 10, 29],
        [10, 17, 10, 22],
        [10, 28, 10, 29]
      ]
    }
  ]
};

/** A test's event that ran `covered` of `src/shapes.nyx`, and passed or failed. */
const ran = (name: string, covered: number[], failedAt?: number): TestRunEvent => ({
  type: "test",
  name,
  module: "shapes",
  test: name,
  file: "src/shapes.nyx",
  line: 20,
  column: 1,
  io: false,
  crashes: null,
  outcome: failedAt === undefined ? "passed" : "failed",
  covered: { "src/shapes.nyx": covered },
  failedAt: failedAt === undefined ? undefined : { file: "src/shapes.nyx", line: failedAt, column: 3 }
});

const range = (startLine: number, startCharacter: number, endLine: number, endCharacter: number): PointRange => ({ startLine, startCharacter, endLine, endCharacter });

test("a line is marked by the innermost points that hold it, not by the points around them", () => {
  const innermost = innermostPoints([range(3, 2, 5, 17), range(4, 11, 4, 17), range(5, 11, 5, 17), range(9, 2, 9, 28), range(9, 16, 9, 21), range(9, 27, 9, 28)]);
  assert.deepEqual(innermost.get(3), [0]);
  assert.deepEqual(innermost.get(4), [1]);
  assert.deepEqual(innermost.get(5), [2]);
  // Both branches of an `if` on one line.
  assert.deepEqual(innermost.get(9), [4, 5]);
  // A point that ends at the start of a line doesn't hold it.
  assert.equal(innermostPoints([range(0, 0, 2, 0)]).get(2), undefined);
});

test("a line only passing tests ran is passed, one a failing test ran is failed, and one no test ran isn't run", () => {
  const model = new CoverageModel();
  model.setPoints(root, points);
  model.setTest("none", "shapes.none", root, ran("none", [0, 1]), "");
  model.setTest("negative", "shapes.negative", root, ran("negative", [3, 4], 10), "assert(sign(0 - 3) == 1)");
  const marks = model.marksOf(file);
  assert.equal(marks.lines.get(3), "passed");
  assert.equal(marks.lines.get(4), "passed");
  assert.equal(marks.lines.get(5), "notRun");
  assert.equal(marks.lines.get(9), "failed");
  // A line with no point, between them, isn't marked.
  assert.equal(marks.lines.get(7), undefined);
  assert.deepEqual(marks.failures, [{ test: "shapes.negative", line: 9, character: 2, message: "assert(sign(0 - 3) == 1)" }]);
});

test("a test's latest run replaces what it ran before, and passing again takes its failure away", () => {
  const model = new CoverageModel();
  model.setPoints(root, points);
  model.setTest("negative", "shapes.negative", root, ran("negative", [3, 4], 10), "it failed");
  model.setTest("negative", "shapes.negative", root, ran("negative", [3, 5]), "");
  const marks = model.marksOf(file);
  assert.equal(marks.lines.get(9), "passed");
  assert.deepEqual(marks.failures, []);
});

test("a run without coverage leaves what a test ran before as it was", () => {
  const model = new CoverageModel();
  model.setPoints(root, points);
  model.setTest("none", "shapes.none", root, ran("none", [0, 1]), "");
  model.setTest("none", "shapes.none", root, { ...ran("none", []), covered: undefined }, "");
  assert.equal(model.marksOf(file).lines.get(4), "passed");
});

test("when a file's points change, what tests that didn't run again ran in it is dropped", () => {
  const model = new CoverageModel();
  model.setPoints(root, points);
  model.setTest("none", "shapes.none", root, ran("none", [0, 1]), "");
  // The same points again leave it as it was.
  model.setPoints(root, points);
  assert.equal(model.marksOf(file).lines.get(4), "passed");
  const moved: PointsEvent = { type: "points", files: [{ file: "src/shapes.nyx", points: [[5, 3, 7, 18], [6, 12, 6, 18], [7, 12, 7, 18]] }] };
  model.setPoints(root, moved);
  assert.equal(model.marksOf(file).lines.get(5), "notRun");
  assert.deepEqual(model.testsRunning(file), []);
});

test("a file's statements are run when any test ran them, or when the test asked about did", () => {
  const model = new CoverageModel();
  model.setPoints(root, points);
  model.setTest("none", "shapes.none", root, ran("none", [0, 1]), "");
  model.setTest("negative", "shapes.negative", root, ran("negative", [3, 4], 10), "");
  assert.deepEqual(
    model.statementsOf(file).map((statement) => statement.executed),
    [true, true, false, true, true, false]
  );
  assert.deepEqual(
    model.statementsOf(file, "none").map((statement) => statement.executed),
    [true, true, false, false, false, false]
  );
  assert.deepEqual(model.statementsOf(file)[1].range, range(4, 11, 4, 17));
  assert.deepEqual(model.testsRunning(file).sort(), ["negative", "none"]);
});

test("a run's carried coverage puts back what tests that didn't run again ran, where their code is now", () => {
  const model = new CoverageModel();
  model.setPoints(root, points);
  model.setTest("none", "shapes.none", root, ran("none", [0, 1]), "");
  // The code moved: what `none` ran is dropped with the old points, and the run's `coverage` object carries it back.
  const moved: PointsEvent = { type: "points", files: [{ file: "src/shapes.nyx", points: [[5, 3, 7, 18], [6, 12, 6, 18], [7, 12, 7, 18]] }] };
  model.setPoints(root, moved);
  assert.equal(model.marksOf(file).lines.get(4), "notRun");
  const changed = model.setCarried(
    root,
    {
      type: "coverage",
      tests: [
        { name: "shapes.none", outcome: "passed", covered: { "src/shapes.nyx": [0, 1] } },
        { name: "shapes.negative", outcome: "failed", covered: { "src/shapes.nyx": [2] }, failedAt: { file: "src/shapes.nyx", line: 7, column: 12, message: "it failed" } }
      ]
    },
    (name) => `id:${name}`
  );
  assert.deepEqual(changed, [file]);
  const marks = model.marksOf(file);
  assert.equal(marks.lines.get(5), "passed");
  assert.equal(marks.lines.get(6), "failed");
  assert.deepEqual(marks.failures, [{ test: "shapes.negative", line: 6, character: 11, message: "it failed" }]);
  assert.deepEqual(model.testsRunning(file).sort(), ["id:shapes.negative", "id:shapes.none"]);
});

test("an edit moves the lines below it by the lines it adds and takes away, and drops the lines it replaces", () => {
  // Two lines typed at the end of line 3.
  const typed = [{ startLine: 3, endLine: 3, text: "\nmore\nmore" }];
  assert.equal(shiftedLine(2, typed), 2);
  assert.equal(shiftedLine(3, typed), 3);
  assert.equal(shiftedLine(4, typed), 6);
  // Lines 5 to 7 replaced by one: 5 stays, 6 and 7 are gone, and 8 is now 6.
  const replaced = [{ startLine: 5, endLine: 7, text: "x" }];
  assert.equal(shiftedLine(5, replaced), 5);
  assert.equal(shiftedLine(6, replaced), undefined);
  assert.equal(shiftedLine(7, replaced), undefined);
  assert.equal(shiftedLine(8, replaced), 6);
  // Several changes at once, each where the text was before the edit.
  assert.equal(shiftedLine(10, [...typed, ...replaced]), 10);
});

test("an edit's stale marks are the marks drawn before it, each on its line as it moved", () => {
  const marks = {
    lines: new Map([
      [1, "passed" as const],
      [4, "failed" as const],
      [6, "notRun" as const]
    ]),
    failures: [{ test: "shapes.negative", line: 4, character: 2, message: "it failed" }]
  };
  const moved = shiftedMarks(marks, [{ startLine: 2, endLine: 2, text: "\n" }]);
  assert.deepEqual([...moved.lines], [
    [1, "passed"],
    [5, "failed"],
    [7, "notRun"]
  ]);
  assert.deepEqual(moved.failures, [{ test: "shapes.negative", line: 5, character: 2, message: "it failed" }]);
  // Lines 3 to 5 deleted into line 3: line 4's mark goes with them, and line 6 is now 4.
  assert.deepEqual([...shiftedMarks(marks, [{ startLine: 3, endLine: 5, text: "" }]).lines], [
    [1, "passed"],
    [4, "notRun"]
  ]);
});
