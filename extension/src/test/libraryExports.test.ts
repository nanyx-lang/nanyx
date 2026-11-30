import { test } from "node:test";
import * as assert from "node:assert/strict";
import { groupsOf, LibraryExportItem, moduleToImport } from "../libraryExports";

const exported = (name: string, kind: LibraryExportItem["kind"], more: Partial<LibraryExportItem> = {}): LibraryExportItem => ({
  name,
  kind,
  signature: `def ${name}`,
  ...more
});

test("a re-exported name imports the module that lists it, not the one that declares it", () => {
  const fromList = exported("Stack.fromList", "attached", { attachedTo: "Stack", import: "import nanyx/collections" });
  assert.equal(moduleToImport(fromList), "nanyx/collections");
});

test("a name that needs no import has no module to import", () => {
  assert.equal(moduleToImport(exported("seq", "type")), undefined);
});

test("exports are grouped by kind, then by the type they attach to, without empty groups", () => {
  const groups = groupsOf([
    exported("Stack.push", "attached", { attachedTo: "Stack" }),
    exported("Stack", "type"),
    exported("Queue.empty", "attached", { attachedTo: "Queue" }),
    exported("Sequence", "context")
  ]);

  assert.deepEqual(
    groups.map((group) => [group.label, group.exports.map((item) => item.name)]),
    [
      ["Types", ["Stack"]],
      ["Contexts", ["Sequence"]],
      ["Queue", ["Queue.empty"]],
      ["Stack", ["Stack.push"]]
    ]
  );
});
