import { test } from "node:test";
import * as assert from "node:assert/strict";
import * as fs from "fs";
import * as path from "path";
import { targetOf } from "../live";
import { entryLenses, entryLine, filesInPackages, runArguments, runDirectory, runTaskDefinition } from "../runTarget";

const app = path.join("/work", "app");
const geometry = path.join(app, "src", "geometry.nyx");
const tool = path.join("/work", "tool.nyx");
const packageOf = (file: string) => (file.startsWith(app + path.sep) ? app : undefined);

test("running a file gives nanyx run the file, and running its package gives it the package's directory, whichever file is open", () => {
  assert.deepEqual(runArguments(targetOf(geometry, undefined), "/tmp/hits.jsonl", false), ["run", "--dbg-to", "/tmp/hits.jsonl", geometry]);
  assert.deepEqual(runArguments(targetOf(geometry, app), "/tmp/hits.jsonl", false), ["run", "--dbg-to", "/tmp/hits.jsonl", app]);
});

test("a run in development mode asks for timings", () => {
  assert.deepEqual(runArguments(targetOf(tool, undefined), "/tmp/hits.jsonl", true), ["run", "--dbg-to", "/tmp/hits.jsonl", "--timings", tool]);
});

test("a package runs in its own directory, and a file in its workspace folder, or else its own directory", () => {
  assert.equal(runDirectory(targetOf(geometry, app), "/work"), app);
  assert.equal(runDirectory(targetOf(geometry, undefined), "/work"), "/work");
  assert.equal(runDirectory(targetOf(tool, undefined), undefined), path.dirname(tool));
});

test("only a file in a package shows the button that runs the package", () => {
  assert.deepEqual(filesInPackages([geometry, tool], packageOf), [geometry]);
});

test("the task that runs a file is of a task type the extension declares, with each of its keys", () => {
  // Without the declaration, VS Code logs "there is no registered task type 'nanyx'" each time a file runs.
  const manifest = JSON.parse(fs.readFileSync(path.join(__dirname, "..", "..", "package.json"), "utf8"));
  const definition = runTaskDefinition(targetOf(geometry, undefined));
  const declared = manifest.contributes.taskDefinitions.find((declared: { type: string }) => declared.type === definition.type);
  assert.ok(declared, `package.json declares no task type '${definition.type}'`);
  for (const key of Object.keys(definition).filter((key) => key !== "type")) {
    assert.ok(key in declared.properties, `the task type '${definition.type}' declares no '${key}'`);
  }
  for (const required of declared.required) {
    assert.ok(required in definition, `the task has no '${required}', which its type requires`);
  }
});
test("entryLine finds the first line marking an entry point, and not one in a comment or of the compiler's own attributes", () => {
  assert.equal(entryLine("module main\n\n@entry\ndef main = {\n}\n"), 2);
  assert.equal(entryLine("@entry def main = {\r\n}\r\n@test\ndef `adds` = {\n  -- @entry\n}\n"), 0);
  assert.equal(entryLine("@test\ndef `adds` = {\n  -- @entry\n}\n@entryish\n"), undefined);
});

test("entryLine finds a part of a program whose host names its own attributes", () => {
  assert.equal(entryLine("module main\n\n@test\ndef `adds` = {}\n\n@allow(unusedBindings)\n@update\ndef update = {}\n\n@view\nexport def view = {}\n"), 6);
  assert.equal(entryLine("@view\n@allow(unusedBindings)\nexport def view = {}\n"), 0);
  assert.equal(entryLine("context Ask = (\n  @resumes\n  ask: () -> int\n)\n\n@extern(\"env\", \"f\")\ndef f: int -> int\n"), undefined);
  assert.equal(entryLine("type A = (\n  @json(name)\n  b: int\n)\ndef a = 1\n"), undefined);
});

test("an @entry's lenses run and debug its package, or else the file", () => {
  const text = "@entry\ndef main = {\n}\n";
  assert.deepEqual(entryLenses(text, geometry, app), [{ line: 0, runs: "package", debugs: app }]);
  assert.deepEqual(entryLenses(text, tool, undefined), [{ line: 0, runs: "file", debugs: tool }]);
  assert.deepEqual(entryLenses("def main = {\n}\n", tool, undefined), []);
});
