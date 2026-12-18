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
exports.EnteredView = void 0;
const fs = __importStar(require("fs"));
const vscode = __importStar(require("vscode"));
const entered_1 = require("./entered");
/**
 * Fades each function of the project's own files that a run didn't enter (see `entered.ts`), so that the code it went
 * through stands out: a trace's replay, until it is unpicked, and a live run that shows every value, until live mode
 * stops or a run shows only `dbg`s. The latest run to report replaces what another faded. It fades the code itself, as
 * the editor fades unused code, where values made stale by an edit fade only their ghost text (see `dbgView.ts`). A
 * file's fading is dropped once it is edited, as its ranges no longer hold; the next run fades it again.
 */
class EnteredView {
    constructor() {
        this.fade = vscode.window.createTextEditorDecorationType({ opacity: "0.45", rangeBehavior: vscode.DecorationRangeBehavior.ClosedClosed });
        this.disposables = [];
        this.ranges = new Map();
        this.disposables.push(this.fade, vscode.window.onDidChangeVisibleTextEditors(() => this.renderAll()), vscode.workspace.onDidChangeTextDocument((event) => event.contentChanges.length > 0 && this.edited(event.document.uri.fsPath)));
    }
    dispose() {
        this.disposables.forEach((disposable) => disposable.dispose());
    }
    /** Fades what `report`, from `source`, says a run didn't enter, in place of what was faded before. */
    show(source, report) {
        this.source = source;
        this.ranges = (0, entered_1.fadedRanges)(report, (file, line) => this.lineOf(file, line));
        this.renderAll();
    }
    /** Stops fading what `source` faded, if what is faded is its. */
    clear(source) {
        if (this.source === source) {
            this.source = undefined;
            this.ranges = new Map();
            this.renderAll();
        }
    }
    /** The text of line `line`, from 1, of the file at `file`: its open document's, or else what is on disk. */
    lineOf(file, line) {
        const open = vscode.workspace.textDocuments.find((document) => document.uri.fsPath === file);
        if (open) {
            return line - 1 < open.lineCount ? open.lineAt(line - 1).text : undefined;
        }
        try {
            return fs.readFileSync(file, "utf8").split(/\r?\n/)[line - 1];
        }
        catch {
            return undefined;
        }
    }
    edited(file) {
        if (this.ranges.delete(file)) {
            this.renderAll();
        }
    }
    renderAll() {
        for (const editor of vscode.window.visibleTextEditors) {
            const ranges = this.ranges.get(editor.document.uri.fsPath) ?? [];
            editor.setDecorations(this.fade, ranges.map((range) => new vscode.Range(range.startLine, range.startCharacter, range.endLine, range.endCharacter)));
        }
    }
}
exports.EnteredView = EnteredView;
//# sourceMappingURL=enteredView.js.map