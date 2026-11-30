"use strict";
Object.defineProperty(exports, "__esModule", { value: true });
exports.packageDescription = packageDescription;
exports.groupsOf = groupsOf;
exports.moduleToImport = moduleToImport;
exports.summaryOf = summaryOf;
/** What a package's line in the tree says beside its name: its version, and that it is shipped if the build doesn't depend on it. */
function packageDescription(item) {
    return [item.version, item.source === "shipped" ? "shipped" : undefined].filter((part) => part).join(" · ");
}
/** The groups a module's exports are shown in, in this order, with attached definitions after them by their type. */
const GROUPS = [
    ["function", "Functions"],
    ["value", "Values"],
    ["type", "Types"],
    ["context", "Contexts"]
];
/** A module's exports in groups: by kind, then the attached definitions by the type they attach to. Empty groups are left out. */
function groupsOf(exports) {
    const byKind = GROUPS.map(([kind, label]) => ({ label, exports: exports.filter((item) => item.kind === kind) }));
    const attachedTo = [...new Set(exports.filter((item) => item.kind === "attached").map((item) => item.attachedTo ?? ""))].sort();
    const attached = attachedTo.map((type) => ({
        label: type,
        exports: exports.filter((item) => item.kind === "attached" && item.attachedTo === type)
    }));
    return [...byKind, ...attached].filter((group) => group.exports.length > 0);
}
/**
 * The module an export's **+** button imports: the one its import names, `nanyx/collections` for `Stack.push`, which
 * a module that re-exports it lists too. None for a name that needs no import, as the prelude's.
 */
function moduleToImport(exported) {
    return exported.import?.replace(/^import\s+/, "");
}
/** The first line of a doc comment, without its links' targets, for a module's line in the tree. */
function summaryOf(documentation) {
    const firstLine = documentation?.split("\n").find((line) => line.trim() !== "");
    return firstLine?.replace(/\[`([^`]+)`\]\([^)]*\)/g, "$1").replace(/`/g, "");
}
//# sourceMappingURL=libraryExports.js.map