"use strict";
var __createBinding = (this && this.__createBinding) || (Object.create ? (function(o, m, k, k2) {
    if (k2 === undefined) k2 = k;
    var desc = Object.getOwnPropertyDescriptor(m, k);
    if (!desc || ("get" in desc ? !m.__esModule : desc.writable || desc.configurable)) {
      desc = { enumerable: true, get: function() { return m[k]; } };
    }
    Object.defineProperty(o, k2, desc);
}) : (function(o, m, k, k2) {
    if (k2 === undefined) k2 = k;
    o[k2] = m[k];
}));
var __setModuleDefault = (this && this.__setModuleDefault) || (Object.create ? (function(o, v) {
    Object.defineProperty(o, "default", { enumerable: true, value: v });
}) : function(o, v) {
    o["default"] = v;
});
var __importStar = (this && this.__importStar) || (function () {
    var ownKeys = function(o) {
        ownKeys = Object.getOwnPropertyNames || function (o) {
            var ar = [];
            for (var k in o) if (Object.prototype.hasOwnProperty.call(o, k)) ar[ar.length] = k;
            return ar;
        };
        return ownKeys(o);
    };
    return function (mod) {
        if (mod && mod.__esModule) return mod;
        var result = {};
        if (mod != null) for (var k = ownKeys(mod), i = 0; i < k.length; i++) if (k[i] !== "default") __createBinding(result, mod, k[i]);
        __setModuleDefault(result, mod);
        return result;
    };
})();
Object.defineProperty(exports, "__esModule", { value: true });
exports.LibraryView = exports.COMMAND_SEARCH = exports.COMMAND_ADD_IMPORT = exports.COMMAND_OPEN_EXPORT = void 0;
const vscode = __importStar(require("vscode"));
const infoView_1 = require("./infoView");
const libraryExports_1 = require("./libraryExports");
/** The language server's requests for the standard library's modules and exports (see `LibraryHandlers` in the compiler). */
const MODULES_REQUEST = "nanyx/libraryModules";
const MODULE_REQUEST = "nanyx/libraryModule";
const PACKAGES_REQUEST = "nanyx/libraryPackages";
const ADD_IMPORT_REQUEST = "nanyx/addImport";
const SEARCH_REQUEST = "nanyx/librarySearch";
exports.COMMAND_OPEN_EXPORT = "nanyx.library.open";
exports.COMMAND_ADD_IMPORT = "nanyx.library.addImport";
exports.COMMAND_SEARCH = "nanyx.library.search";
/**
 * The *Library* view: the standard library's public modules, the prelude first, then the packages the active Nanyx
 * document can use (see `nanyx/libraryPackages`), each with its public modules. Each module lists what it exports, what
 * it re-exports included, grouped by kind, attached definitions under the type they attach to. An export opens its
 * declaration in its source, and its button adds the import it needs to the active document.
 */
class LibraryView {
    constructor(client) {
        this.client = client;
        this.changed = new vscode.EventEmitter();
        this.onDidChangeTreeData = this.changed.event;
        /** Each module's exports, asked for once per server, and a package's once per document too. */
        this.exports = new Map();
        /** The Nanyx document last active, whose build's packages are listed. */
        this.document = activeNanyxDocument();
        this.registrations = [
            vscode.window.registerTreeDataProvider(LibraryView.viewId, this),
            vscode.window.onDidChangeActiveTextEditor(() => {
                const document = activeNanyxDocument();
                if (document && document.toString() !== this.document?.toString()) {
                    this.document = document;
                    this.changed.fire();
                }
            }),
            // A change to a manifest can change what a document depends on.
            vscode.workspace.onDidSaveTextDocument((saved) => {
                if (saved.fileName.endsWith(".nyxp")) {
                    this.refresh();
                }
            }),
            vscode.commands.registerCommand(exports.COMMAND_OPEN_EXPORT, (location) => (0, infoView_1.openLocation)(location)),
            vscode.commands.registerCommand(exports.COMMAND_ADD_IMPORT, (node) => {
                const module = node.kind === "export" ? (0, libraryExports_1.moduleToImport)(node.export) : undefined;
                if (module) {
                    void this.addImport(module);
                }
            }),
            vscode.commands.registerCommand(exports.COMMAND_SEARCH, () => this.search())
        ];
    }
    /** Lists the library again, as the server now running has it. */
    refresh() {
        this.exports.clear();
        this.changed.fire();
    }
    dispose() {
        this.registrations.forEach((registration) => registration.dispose());
        this.changed.dispose();
    }
    async getChildren(node) {
        const client = this.client();
        if (!client) {
            return [];
        }
        if (!node) {
            const document = this.document && client.code2ProtocolConverter.asUri(this.document);
            const [modules, packages] = await Promise.all([
                client.sendRequest(MODULES_REQUEST, {}),
                // A compiler older than the request lists no packages.
                client
                    .sendRequest(PACKAGES_REQUEST, { textDocument: document ? { uri: document } : undefined })
                    .catch(() => [])
            ]);
            return [
                ...modules.map((module) => ({ kind: "module", module })),
                ...packages.map((item) => ({ kind: "package", package: item, document }))
            ];
        }
        if (node.kind === "package") {
            return node.package.modules.map((module) => ({ kind: "module", module, document: node.document }));
        }
        if (node.kind === "module") {
            return (0, libraryExports_1.groupsOf)(await this.exportsOf(client, node.module.name, node.document)).map((group) => ({ kind: "group", ...group }));
        }
        if (node.kind === "group") {
            return node.exports.map((item) => ({ kind: "export", export: item }));
        }
        return [];
    }
    getTreeItem(node) {
        switch (node.kind) {
            case "package": {
                const item = new vscode.TreeItem(node.package.name, vscode.TreeItemCollapsibleState.Collapsed);
                item.description = (0, libraryExports_1.packageDescription)(node.package);
                item.iconPath = new vscode.ThemeIcon("library");
                return item;
            }
            case "module": {
                const item = new vscode.TreeItem(node.module.name, vscode.TreeItemCollapsibleState.Collapsed);
                item.description = (0, libraryExports_1.summaryOf)(node.module.documentation);
                item.tooltip = node.module.documentation ? new vscode.MarkdownString(node.module.documentation) : undefined;
                item.iconPath = new vscode.ThemeIcon("package");
                return item;
            }
            case "group": {
                const item = new vscode.TreeItem(node.label, vscode.TreeItemCollapsibleState.Collapsed);
                item.description = `${node.exports.length}`;
                return item;
            }
            case "export": {
                const exported = node.export;
                const item = new vscode.TreeItem(exported.name, vscode.TreeItemCollapsibleState.None);
                // A nominal type is marked before its definition, which leaves a private one's shape out.
                item.description = (exported.nominal ? `${exported.nominal} · ` : "") + exported.signature.replace(/\s+/g, " ");
                item.tooltip = tooltipOf(exported);
                item.iconPath = new vscode.ThemeIcon(iconOf(exported.kind));
                // Only an export with an import to add has the button.
                item.contextValue = exported.import ? "importable" : "export";
                if (exported.location) {
                    item.command = { title: "Open", command: exports.COMMAND_OPEN_EXPORT, arguments: [exported.location] };
                }
                return item;
            }
        }
    }
    exportsOf(client, module, document) {
        const key = document ? `${module} ${document}` : module;
        let exports = this.exports.get(key);
        if (!exports) {
            const textDocument = document ? { uri: document } : undefined;
            exports = client.sendRequest(MODULE_REQUEST, { name: module, textDocument }).then((found) => found ?? []);
            this.exports.set(key, exports);
        }
        return exports;
    }
    /**
     * *Search library by type*: a quick pick that searches the library, and the packages the document can use, by name, by
     * type or both as you type, and inserts
     * the chosen name at the cursor with the import it needs.
     */
    async search() {
        const client = this.client();
        if (!client) {
            void vscode.window.showWarningMessage("Nanyx: the language server is not running.");
            return;
        }
        const editor = vscode.window.activeTextEditor;
        const pick = vscode.window.createQuickPick();
        pick.placeholder = "A name, a type (bool -> string), or both (trim: string -> string)";
        pick.matchOnDescription = true;
        pick.matchOnDetail = true;
        let timer;
        let latest = 0;
        pick.onDidChangeValue((query) => {
            clearTimeout(timer);
            timer = setTimeout(async () => {
                const asked = ++latest;
                if (query.trim() === "") {
                    pick.items = [];
                    return;
                }
                pick.busy = true;
                // The packages of the Nanyx document last active are searched too.
                const document = this.document && client.code2ProtocolConverter.asUri(this.document);
                const result = await client.sendRequest(SEARCH_REQUEST, { query, textDocument: document ? { uri: document } : undefined });
                // An answer a later query has overtaken is dropped.
                if (asked !== latest) {
                    return;
                }
                pick.busy = false;
                // VS Code filters the items by the text typed, which a query by type never contains, so each item is
                // always shown.
                pick.items = result.error
                    ? [{ label: result.error, alwaysShow: true }]
                    : result.matches.map((found) => ({
                        label: found.name,
                        description: found.signature.replace(/\s+/g, " "),
                        detail: detailOf(found),
                        alwaysShow: true,
                        found
                    }));
            }, 200);
        });
        pick.onDidAccept(async () => {
            const found = pick.selectedItems[0]?.found;
            pick.hide();
            if (!found) {
                return;
            }
            if (!editor || editor.document.languageId !== "nanyx") {
                if (found.location) {
                    await (0, infoView_1.openLocation)(found.location);
                }
                return;
            }
            await editor.edit((builder) => editor.selections.forEach((selection) => builder.replace(selection, insertedName(found.name))));
            if (found.import) {
                await this.addImport(found.import.replace(/^import\s+/, ""), editor);
            }
        });
        pick.onDidHide(() => {
            clearTimeout(timer);
            pick.dispose();
        });
        pick.show();
    }
    /** Imports a module into a Nanyx document, the active one by default, where the missing-import quick fix would put it. */
    async addImport(module, editor = vscode.window.activeTextEditor) {
        const client = this.client();
        if (!client) {
            return;
        }
        if (!editor || editor.document.languageId !== "nanyx") {
            void vscode.window.showWarningMessage("Nanyx: open a .nyx file to add the import to.");
            return;
        }
        const edits = await client.sendRequest(ADD_IMPORT_REQUEST, {
            textDocument: { uri: client.code2ProtocolConverter.asUri(editor.document.uri) },
            module
        });
        if (edits === null) {
            void vscode.window.showWarningMessage(`Nanyx: ${editor.document.fileName} does not parse, so the import was not added.`);
            return;
        }
        if (edits.length === 0) {
            vscode.window.setStatusBarMessage(`Nanyx: ${module} is already imported`, 3000);
            return;
        }
        const workspaceEdit = new vscode.WorkspaceEdit();
        for (const edit of edits) {
            const { start, end } = edit.range;
            workspaceEdit.replace(editor.document.uri, new vscode.Range(start.line, start.character, end.line, end.character), edit.newText);
        }
        await vscode.workspace.applyEdit(workspaceEdit);
    }
}
exports.LibraryView = LibraryView;
LibraryView.viewId = "nanyx.library";
/** An export's signature, doc comment and the import it needs, as hover shows them. */
function tooltipOf(exported) {
    const tooltip = new vscode.MarkdownString();
    tooltip.appendCodeblock(exported.signature, "nanyx");
    if (exported.documentation) {
        tooltip.appendMarkdown(`\n\n${exported.documentation}`);
    }
    if (exported.import) {
        tooltip.appendMarkdown("\n\n");
        tooltip.appendCodeblock(exported.import, "nanyx");
    }
    return tooltip;
}
/** A match's import and the contexts it still needs, for its second line in the quick pick. */
function detailOf(found) {
    const parts = [found.import, found.needs.length > 0 ? `needs ${found.needs.join(", ")}` : undefined].filter((part) => part);
    return parts.length > 0 ? parts.join(" · ") : undefined;
}
/** The name source writes for a match: a context's member by its own name (`toString`), anything else as listed. */
function insertedName(name) {
    const member = name.lastIndexOf(").");
    return member >= 0 ? name.substring(member + 2) : name;
}
/** The active editor's document, if it is a Nanyx file on disk, whose build's packages the view lists. */
function activeNanyxDocument() {
    const document = vscode.window.activeTextEditor?.document;
    return document?.languageId === "nanyx" && document.uri.scheme === "file" ? document.uri : undefined;
}
function iconOf(kind) {
    switch (kind) {
        case "function":
        case "attached":
            return "symbol-function";
        case "value":
            return "symbol-constant";
        case "type":
            return "symbol-class";
        case "context":
            return "symbol-interface";
    }
}
//# sourceMappingURL=library.js.map