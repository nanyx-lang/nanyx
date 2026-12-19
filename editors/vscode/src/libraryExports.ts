import type { LspLocation } from "./infoView";

/** A name a module exports, as `nanyx/libraryModule` gives it (see `LibraryExportItem` in the language server). */
export interface LibraryExportItem {
  name: string;
  kind: "function" | "value" | "type" | "context" | "attached";
  attachedTo?: string;
  /** `protected` or `private` for a nominal type or context. */
  nominal?: "protected" | "private";
  signature: string;
  documentation?: string;
  import?: string;
  location?: LspLocation;
}

/** A module, as `nanyx/libraryModules` and `nanyx/libraryPackages` give it: its import path and its doc comment. */
export interface LibraryModuleItem {
  name: string;
  documentation?: string;
}

/** A package the *Library* view lists beside the standard library, as `nanyx/libraryPackages` gives it. */
export interface LibraryPackageItem {
  name: string;
  version?: string;
  /** `dependency`: the active document's build depends on it; `shipped`: the compiler ships it, and it could. */
  source: "dependency" | "shipped";
  modules: LibraryModuleItem[];
}

/** What a package's line in the tree says beside its name: its version, and that it is shipped if the build doesn't depend on it. */
export function packageDescription(item: LibraryPackageItem): string {
  return [item.version, item.source === "shipped" ? "shipped" : undefined].filter((part) => part).join(" · ");
}

/** A group of a module's exports in the *Library* view. */
export interface ExportGroup {
  label: string;
  exports: LibraryExportItem[];
}

/** The groups a module's exports are shown in, in this order, with attached definitions after them by their type. */
const GROUPS: [LibraryExportItem["kind"], string][] = [
  ["function", "Functions"],
  ["value", "Values"],
  ["type", "Types"],
  ["context", "Contexts"]
];

/** A module's exports in groups: by kind, then the attached definitions by the type they attach to. Empty groups are left out. */
export function groupsOf(exports: LibraryExportItem[]): ExportGroup[] {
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
export function moduleToImport(exported: LibraryExportItem): string | undefined {
  return exported.import?.replace(/^import\s+/, "");
}

/** The first line of a doc comment, without its links' targets, for a module's line in the tree. */
export function summaryOf(documentation: string | undefined): string | undefined {
  const firstLine = documentation?.split("\n").find((line) => line.trim() !== "");
  return firstLine?.replace(/\[`([^`]+)`\]\([^)]*\)/g, "$1").replace(/`/g, "");
}
