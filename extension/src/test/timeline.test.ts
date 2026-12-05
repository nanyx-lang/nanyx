import { test } from "node:test";
import * as assert from "node:assert/strict";
import * as http from "http";
import { AddressInfo } from "net";
import { carriedStep, childrenOf, differs, ModelNode, nodeOf, pageSize, parseValue, PartRange, split, Steps, ValueTree, valueAt } from "../timeline";
import { commandLine, replayFromStart, replayPath, send, servedAddress, timelinePath } from "../timelineClient";

/** The names of a value's parts, and their texts. */
const partsOf = (value: ValueTree) => value.parts.map(([name, part]) => [name, part.text]);

test("a value dbg writes is read as the debugger reads it: a record by its fields, a tuple by its places", () => {
  assert.deepEqual(partsOf(parseValue('(count = 3, name = "Ada, B")')), [["count", "3"], ["name", '"Ada, B"']]);
  assert.deepEqual(partsOf(parseValue("(1, (2, 3))")), [["0", "1"], ["1", "(2, 3)"]]);
  assert.deepEqual(partsOf(parseValue("(1, (2, 3))").parts[1][1]), [["0", "2"], ["1", "3"]]);
  // One value in brackets is that value.
  assert.deepEqual(parseValue("(5)"), { text: "(5)", parts: [] });
  assert.deepEqual(parseValue("()"), { text: "()", parts: [] });
});

test("a list, a map, a set, a tag and a nominal type expand into their parts, and anything else is a leaf", () => {
  assert.deepEqual(partsOf(parseValue("[1, 2]")), [["[0]", "1"], ["[1]", "2"]]);
  assert.deepEqual(partsOf(parseValue('Map["tea" => 3, "milk" => 1]')), [['"tea"', "3"], ['"milk"', "1"]]);
  assert.deepEqual(partsOf(parseValue("Set[1, 2]")), [["[0]", "1"], ["[1]", "2"]]);
  assert.deepEqual(partsOf(parseValue("#todo((done = false, title = \"Milk\"))")), [["done", "false"], ["title", '"Milk"']]);
  assert.deepEqual(parseValue("#some(1)"), { text: "#some(1)", parts: [] });
  assert.deepEqual(partsOf(parseValue('Person(name = "Ada")')), [["name", '"Ada"']]);
  assert.deepEqual(parseValue("<function int -> int>"), { text: "<function int -> int>", parts: [] });
  assert.deepEqual(parseValue("#increment"), { text: "#increment", parts: [] });
});

test("splitting keeps a separator inside brackets, a string or a char to its part, and refuses what isn't closed", () => {
  assert.deepEqual(split(", ", '1, "a, b", \',\', (2, 3), <function int, int -> int>'), ["1", '"a, b"', "','", "(2, 3)", "<function int, int -> int>"]);
  assert.equal(split(", ", "(1, 2"), undefined);
  assert.equal(split(", ", "1)"), undefined);
  assert.equal(split(", ", '"open'), undefined);
});

/** The tree's rows under `node`, each as its name and how it changed, or a group as its bounds. */
const rowsOf = (rows: (ModelNode | PartRange)[]) =>
  rows.map((row) => ("start" in row ? `[${row.start}..${row.end - 1}]${row.changedInside ? " *" : ""}` : `${row.name} ${row.change}${row.changedInside ? " inside" : ""}`));

test("the parts of a model that differ from the step before's are marked, and a value is marked through its changed parts", () => {
  const before = parseValue('(count = 1, todos = [(done = false, title = "Milk")], name = "Ada")');
  const after = parseValue('(count = 2, todos = [(done = true, title = "Milk"), (done = false, title = "Tea")], name = "Ada")');
  const root = nodeOf("model", "", after, before, false);
  assert.equal(root.change, "same");
  assert.equal(root.changedInside, true);
  assert.deepEqual(rowsOf(childrenOf(root, before, false)), ["count changed", "todos changed", "name same"]);
  // A list whose length changed is changed whole; one of the same length is marked through its elements.
  const sameLength = parseValue('(todos = [(done = true, title = "Milk")])');
  const todos = childrenOf(nodeOf("model", "", sameLength, before, false), before, false)[0] as ModelNode;
  assert.deepEqual(rowsOf([todos]), ["todos same inside"]);
  const first = childrenOf(todos, valueAt(before, todos.path), false)[0] as ModelNode;
  assert.deepEqual(rowsOf(childrenOf(first, valueAt(before, first.path), false)), ["done changed", "title same"]);
});

test("a part the step before didn't have is added, and nothing is marked at the first step", () => {
  const before = parseValue("(count = 1)");
  const after = parseValue("(count = 1, name = \"Ada\")");
  assert.deepEqual(rowsOf(childrenOf(nodeOf("model", "", after, before, false), before, false)), ["count same", "name added"]);
  const renamed = parseValue("(total = 1)");
  assert.deepEqual(rowsOf(childrenOf(nodeOf("model", "", renamed, before, false), before, false)), ["total added"]);
  assert.deepEqual(rowsOf(childrenOf(nodeOf("model", "", after, undefined, true), undefined, true)), ["count same", "name same"]);
});

test("whether a value differs from another is decided part by part, by the names and texts of its leaves", () => {
  assert.equal(differs(parseValue("(a = 1, b = 2)"), parseValue("(a = 1, b = 2)")), false);
  assert.equal(differs(parseValue("(a = 1, b = 2)"), parseValue("(a = 1, b = 3)")), true);
  assert.equal(differs(parseValue("(a = 1, b = 2)"), parseValue("(a = 1, c = 2)")), true);
  assert.equal(differs(parseValue("[1, 2]"), parseValue("[1, 2, 3]")), true);
  assert.equal(differs(parseValue("1"), undefined), true);
});

test("a long list is shown a page at a time, each group expanding into its elements", () => {
  const length = pageSize * 2 + 5;
  const list = (changedAt: number) => parseValue(`[${Array.from({ length }, (_, index) => (index === changedAt ? 99 : index)).join(", ")}]`);
  const before = list(-1);
  const after = list(150);
  const node = nodeOf("items", "/items", after, before, false);
  const groups = childrenOf(node, before, false);
  assert.deepEqual(rowsOf(groups), ["[0..99]", "[100..199] *", "[200..204]"]);
  const page = childrenOf(node, before, false, groups[1] as PartRange);
  assert.equal(page.length, pageSize);
  assert.deepEqual(rowsOf(page.slice(49, 52)), ["[149] same", "[150] changed", "[151] same"]);
});

test("the view follows the newest step while the app runs, and the step chosen while it is paused", () => {
  const steps = new Steps();
  assert.equal(steps.selected, undefined);
  assert.deepEqual(steps.missing(3), [0, 1, 2]);
  steps.add([{ number: 0, message: "" }, { number: 1, message: "#increment" }, { number: 2, message: "#increment" }]);
  assert.equal(steps.selected, 2);
  steps.choose(1);
  assert.equal(steps.paused, true);
  assert.equal(steps.selected, 1);
  // Paused, a step that came anyway leaves the choice as it is.
  assert.deepEqual(steps.missing(4), [3]);
  steps.add([{ number: 3, message: "#decrement" }]);
  assert.equal(steps.selected, 1);
  steps.resume();
  assert.equal(steps.selected, 3);
  steps.pause();
  assert.equal(steps.selected, 3);
  steps.choose(10);
  assert.equal(steps.selected, 3);
});

test("resuming from a step drops the steps after it, and an app with fewer steps than known starts the view again", () => {
  const steps = new Steps();
  steps.missing(4);
  steps.add([0, 1, 2, 3].map((number) => ({ number, message: `#m${number}` })));
  steps.choose(1);
  steps.resumeFrom(1);
  assert.deepEqual(steps.all.map((step) => step.number), [0, 1]);
  assert.equal(steps.paused, false);
  assert.deepEqual(steps.missing(3), [2]);
  steps.add([{ number: 2, message: "#m2" }]);
  // The page reloaded: its timeline is new, and shorter.
  assert.deepEqual(steps.missing(1), [0]);
  assert.equal(steps.count, 0);
  // A step that isn't the next one known is left out.
  steps.add([{ number: 5, message: "#late" }]);
  assert.equal(steps.count, 0);
});

test("the address nanyx run says it serves at is read from its line, and a command is written with its step", () => {
  assert.equal(servedAddress("Serving http://localhost:3000/ (Ctrl+C to stop): the page reloads when a source file changes"), "http://localhost:3000/");
  assert.equal(servedAddress("Serving http://localhost:8080/, with the client's page (Ctrl+C to stop)"), "http://localhost:8080/");
  assert.equal(servedAddress("Built again: the page reloads."), undefined);
  assert.equal(commandLine("model", 3), "model 3");
  assert.equal(commandLine("count"), "count");
});

test("a command is posted to the relay and answered with the page's answer, or why there is none", async () => {
  const commands: string[] = [];
  const server = http.createServer((request, response) => {
    let body = "";
    request.on("data", (chunk) => (body += chunk));
    request.on("end", () => {
      if (request.url !== timelinePath || request.method !== "POST") {
        response.writeHead(404).end("Not Found");
      } else if (body === "count") {
        commands.push(body);
        response.writeHead(200).end("2");
      } else {
        commands.push(body);
        response.writeHead(504).end("No page of the app answered: open it in a browser, served by nanyx run.");
      }
    });
  });
  await new Promise<void>((resolve) => server.listen(0, "127.0.0.1", resolve));
  const address = `http://127.0.0.1:${(server.address() as AddressInfo).port}/`;
  try {
    assert.deepEqual(await send(address, "count"), { ok: true, text: "2" });
    assert.deepEqual(await send(address, "model 1"), { ok: false, reason: "No page of the app answered: open it in a browser, served by nanyx run." });
    assert.deepEqual(commands, ["count", "model 1"]);
  } finally {
    server.close();
  }
  const nothing = await send(address, "count");
  assert.equal(nothing.ok, false);
});

test("Replay from start asks the server to have the page replay, and says how many times it has been asked", async () => {
  let replays = 0;
  const server = http.createServer((request, response) => {
    if (request.url === replayPath && request.method === "POST") response.writeHead(200).end(String(++replays));
    else response.writeHead(404).end("Not Found");
  });
  await new Promise<void>((resolve) => server.listen(0, "127.0.0.1", resolve));
  const address = `http://127.0.0.1:${(server.address() as AddressInfo).port}/`;
  try {
    assert.deepEqual(await replayFromStart(address), { ok: true, text: "1" });
    assert.deepEqual(await replayFromStart(address), { ok: true, text: "2" });
  } finally {
    server.close();
  }
});

test("a step the page carried is debugged as it is, and one it couldn't carry says why", () => {
  const step = '(model=#value(3),message=#value(#increment),raw="[]")';
  assert.deepEqual(carriedStep(`${step}\n`), { ok: true, text: step });
  assert.deepEqual(carriedStep("Step 0 is the first, which no update made"), { ok: false, reason: "Step 0 is the first, which no update made" });
  assert.deepEqual(carriedStep(`(model=#unwritable((path="Model.seen",reason="is a set, which isn't carried yet")),message=#value(#add),raw="[]")`), {
    ok: false,
    reason: "its model can't be carried: Model.seen is a set, which isn't carried yet"
  });
});