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
exports.CoverageView = exports.COMMAND_TOGGLE_COVERAGE = void 0;
const vscode = __importStar(require("vscode"));
const testCoverage_1 = require("./testCoverage");
/** The command that shows or hides the coverage marks. */
exports.COMMAND_TOGGLE_COVERAGE = "nanyx.toggleCoverage";
/**
 * A gutter icon, as an SVG: a bar, or for a failure a cross, in `color`; when `stale`, the bar hatched, stripes of the
 * colour across it, and the cross faded, for marks from before the file was edited.
 */
function icon(color, cross = false, stale = false) {
    const shape = cross
        ? `<path d="M4 4 L12 12 M12 4 L4 12" stroke="${color}" stroke-width="2.5" stroke-linecap="round"${stale ? ' opacity="0.45"' : ""}/>`
        : stale
            ? `<defs><pattern id="h" width="4" height="4" patternUnits="userSpaceOnUse" patternTransform="rotate(45)"><rect width="2" height="4" fill="${color}"/></pattern></defs><rect x="5" y="0" width="6" height="16" fill="url(#h)"/>`
            : `<rect x="6" y="0" width="4" height="16" fill="${color}"/>`;
    return vscode.Uri.parse(`data:image/svg+xml;utf8,${encodeURIComponent(`<svg xmlns="http://www.w3.org/2000/svg" width="16" height="16">${shape}</svg>`)}`);
}
/**
 * The decoration of a line in a state: a bar in the gutter of the colour `svgColor`, hatched when `stale`, and a mark
 * in the overview ruler of the theme's colour `color`.
 */
function lineDecoration(svgColor, color, stale = false) {
    return vscode.window.createTextEditorDecorationType({
        gutterIconPath: icon(svgColor, false, stale),
        gutterIconSize: "contain",
        overviewRulerColor: new vscode.ThemeColor(color),
        overviewRulerLane: vscode.OverviewRulerLane.Left,
        rangeBehavior: vscode.DecorationRangeBehavior.ClosedClosed
    });
}
function markDecorations(stale) {
    return {
        lines: {
            passed: lineDecoration("#3FB950", "nanyx.coveragePassed", stale),
            failed: lineDecoration("#F85149", "nanyx.coverageFailed", stale),
            notRun: lineDecoration("#8B949E80", "nanyx.coverageNotRun", stale)
        },
        failure: vscode.window.createTextEditorDecorationType({
            gutterIconPath: icon("#F85149", true, stale),
            gutterIconSize: "contain",
            overviewRulerColor: new vscode.ThemeColor("nanyx.coverageFailed"),
            overviewRulerLane: vscode.OverviewRulerLane.Left,
            rangeBehavior: vscode.DecorationRangeBehavior.ClosedClosed
        })
    };
}
/** What hovering a line with a hatched mark says: what hatching means. */
const staleHover = new vscode.MarkdownString("**Hatched coverage mark**: what the tests ran before this file was edited, moved with the text. It's redrawn when the " +
    "next run reports the file, as live tests' run does on save. Green: only passing tests ran the line; red: a failing test " +
    "did; grey: no test did.");
/**
 * The coverage marks (see `testCoverage.ts`): a green bar beside each line only passing tests ran, a red one beside each
 * line a failing test ran, a grey one beside each line that can run and no test ran, and a red cross where a test
 * failed, with the failure on hover. They are drawn from what the last runs that recorded coverage reported, from the
 * Testing view or live mode. Once a file is edited, its marks are stale: they are kept as they were last drawn, moved
 * with each edit (`shiftedMarks`), and drawn hatched, saying so on hover, until a run reports the file again and they
 * are drawn afresh.
 */
class CoverageView {
    constructor(model) {
        this.model = model;
        this.fresh = markDecorations(false);
        this.stale = markDecorations(true);
        this.disposables = [];
        /** The marks last drawn fresh in each file, by its path, which an edit makes stale. */
        this.lastDrawn = new Map();
        /** The stale marks of each file edited since a run last reported it, moved with its edits. */
        this.staleMarks = new Map();
        this.hidden = false;
        this.disposables.push(...Object.values(this.fresh.lines), this.fresh.failure, ...Object.values(this.stale.lines), this.stale.failure, vscode.window.onDidChangeVisibleTextEditors(() => this.render()), vscode.workspace.onDidChangeTextDocument((event) => this.edited(event)), vscode.commands.registerCommand(exports.COMMAND_TOGGLE_COVERAGE, () => {
            this.hidden = !this.hidden;
            this.render();
        }));
    }
    dispose() {
        clearTimeout(this.renderTimer);
        this.disposables.forEach((disposable) => disposable.dispose());
    }
    /** Draws the marks again, a moment later, once for the several tests a run reports together; `files` are reported afresh. */
    changed(files) {
        for (const file of files) {
            this.staleMarks.delete(file);
        }
        clearTimeout(this.renderTimer);
        this.renderTimer = setTimeout(() => this.render(), 50);
    }
    /** Takes every mark down, as when coverage is turned off. */
    clear() {
        this.model.clear();
        this.lastDrawn.clear();
        this.staleMarks.clear();
        this.render();
    }
    /** After an edit of a file: its marks are stale, moved with the edit, and drawn hatched. */
    edited(event) {
        const file = event.document.uri.fsPath;
        const marks = this.staleMarks.get(file) ?? this.lastDrawn.get(file);
        if (event.contentChanges.length === 0 || !marks) {
            return;
        }
        const changes = event.contentChanges.map((change) => ({ startLine: change.range.start.line, endLine: change.range.end.line, text: change.text }));
        this.staleMarks.set(file, (0, testCoverage_1.shiftedMarks)(marks, changes));
        this.render(file);
    }
    /** Draws the marks in each visible editor, or in those of `only`'s file: hatched where the file is edited since. */
    render(only) {
        for (const editor of vscode.window.visibleTextEditors) {
            const file = editor.document.uri.fsPath;
            if (only !== undefined && file !== only) {
                continue;
            }
            const staleMarks = this.staleMarks.get(file);
            const marks = this.hidden ? undefined : staleMarks ?? this.model.marksOf(file);
            if (marks && !staleMarks) {
                this.lastDrawn.set(file, marks);
            }
            this.draw(editor, staleMarks ? this.stale : this.fresh, marks, staleMarks !== undefined);
            this.draw(editor, staleMarks ? this.fresh : this.stale, undefined, false);
        }
    }
    /** Draws `marks` in `editor` with `decorations`, or none; stale ones say what hatching means on hover. */
    draw(editor, decorations, marks, isStale) {
        const failedLines = new Set((marks?.failures ?? []).map((failure) => failure.line));
        const byState = { passed: [], failed: [], notRun: [] };
        for (const [line, state] of marks?.lines ?? []) {
            // A line a test failed at has its cross, not a bar.
            if (line < editor.document.lineCount && !failedLines.has(line)) {
                byState[state].push({ range: editor.document.lineAt(line).range, hoverMessage: isStale ? staleHover : undefined });
            }
        }
        for (const state of Object.keys(byState)) {
            editor.setDecorations(decorations.lines[state], byState[state]);
        }
        editor.setDecorations(decorations.failure, [...failedLines]
            .filter((line) => line < editor.document.lineCount)
            .map((line) => {
            const hover = new vscode.MarkdownString();
            for (const failure of (marks?.failures ?? []).filter((each) => each.line === line)) {
                hover.appendMarkdown(`**${failure.test}** failed here${isStale ? ", before this file was edited" : ""}\n\n`);
                hover.appendCodeblock(failure.message, "text");
            }
            return { range: editor.document.lineAt(line).range, hoverMessage: isStale ? [hover, staleHover] : hover };
        }));
    }
}
exports.CoverageView = CoverageView;
//# sourceMappingURL=coverageView.js.map