import { test } from "node:test";
import * as assert from "node:assert/strict";
import * as path from "path";
import { CoverageModel, innermostPoints, PointRange } from "../testCoverage";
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
