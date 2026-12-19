import { test } from "node:test";
import * as assert from "node:assert/strict";
import * as path from "path";
import { EnteredReport, fadedRanges, parseChannelLine, replayReport } from "../entered";
import { parseLine } from "../tests";

const root = path.join("/work", "todo.api");
const main = path.join(root, "src", "main.nyx");

/** Lines of `src/main.nyx`, by number from 1, as far as the tests read them. */
const lines: Record<number, string> = {
  22: "def main: [KeyValue] Request -> Response = { request ->",
  47: "def create: [KeyValue] string -> Response = { body ->",
  92: "def withTodo: [KeyValue, c] string, ([c] Todo -> Response) -> Response = { id, answer ->"
};
const lineText = (file: string, line: number) => (file === main ? lines[line] : undefined);

/** What a replay of `GET /todos/9` reports, as `nanyx traces replay --format json` writes it. */
const replayed = [
  JSON.stringify({ type: "start", name: "todo.api", tests: 1, seed: 0, deferredErrors: 0 }),
  JSON.stringify({
    type: "functions",
    functions: [
      { file: "src/main.nyx", line: 22, column: 44, endLine: 34, endColumn: 2, name: "main" },
      { file: "src/main.nyx", line: 29, column: 47, endLine: 29, endColumn: 70 },
      { file: "src/main.nyx", line: 47, column: 45, endLine: 51, endColumn: 2, name: "create" },
      { file: "src/main.nyx", line: 49, column: 39, endLine: 49, endColumn: 75 },
      { file: "src/main.nyx", line: 92, column: 74, endLine: 99, endColumn: 2, name: "withTodo" }
    ]
  }),
  JSON.stringify({
    type: "test",
    name: "GET /todos/9",
    outcome: "passed",
    dbg: [],
    entered: [
      { file: "src/main.nyx", line: 22, column: 44 },
      { file: "src/main.nyx", line: 92, column: 74 }
    ]
  })
].map(parseLine);

/** The report a replay's events give. */
function reportOf(): EnteredReport {
  const functions = replayed.find((event) => event?.type === "functions");
  const run = replayed.find((event) => event?.type === "test");
  assert.ok(functions?.type === "functions" && run?.type === "test");
  return replayReport(root, functions.functions, run.entered ?? []);
}

test("a replay fades each function it didn't enter, a def's from the start of its line, a lambda's from where it starts", () => {
  assert.deepEqual(fadedRanges(reportOf(), lineText).get(main), [
    // The lambda `withTodo` is given in `GET /todos/<id>`'s arm, which `main` reached but `withTodo` never called.
    { startLine: 28, startCharacter: 46, endLine: 28, endCharacter: 69 },
    // `create` fades whole, and the lambda inside it with it.
    { startLine: 46, startCharacter: 0, endLine: 50, endCharacter: 1 }
  ]);
});

test("a function entered, or one listed at the same place as one entered, doesn't fade", () => {
  const report: EnteredReport = {
    functions: [
      { file: main, line: 47, column: 45, endLine: 51, endColumn: 2, name: "create" },
      { file: main, line: 47, column: 45, endLine: 51, endColumn: 2, name: "create" }
    ],
    entered: [{ file: main, line: 47, column: 45 }]
  };
  assert.equal(fadedRanges(report, lineText).size, 0);
});

test("a def whose line can't be read fades from where its function starts", () => {
  const report: EnteredReport = { functions: [{ file: path.join(root, "gone.nyx"), line: 3, column: 12, endLine: 5, endColumn: 2, name: "gone" }], entered: [] };
  assert.deepEqual(fadedRanges(report, lineText).get(path.join(root, "gone.nyx")), [{ startLine: 2, startCharacter: 11, endLine: 4, endCharacter: 1 }]);
});

test("a live run's channel lists its functions and those it entered, and nothing else is either", () => {
  const listed = parseChannelLine(JSON.stringify({ kind: "function", file: main, line: 47, column: 45, endLine: 51, endColumn: 2, name: "create", seq: 0 }));
  assert.deepEqual(listed, { kind: "function", function: { file: main, line: 47, column: 45, endLine: 51, endColumn: 2, name: "create" } });
  assert.deepEqual(parseChannelLine(JSON.stringify({ kind: "entered", file: main, line: 22, column: 44, seq: 1 })), {
    kind: "entered",
    entered: { file: main, line: 22, column: 44 }
  });
  assert.equal(parseChannelLine(JSON.stringify({ kind: "value", file: main, line: 23, column: 3, value: "1", seq: 2 })), undefined);
  assert.equal(parseChannelLine("not json"), undefined);
});
