import { test } from "node:test";
import * as assert from "node:assert/strict";
import * as path from "path";
import { targetOf } from "../live";
import { filesInPackages, runArguments, runDirectory } from "../runTarget";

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
