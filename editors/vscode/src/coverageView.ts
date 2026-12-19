import * as vscode from "vscode";
import { CoverageModel, FileMarks, LineState, shiftedMarks } from "./testCoverage";

/** The command that shows or hides the coverage marks. */
export const COMMAND_TOGGLE_COVERAGE = "nanyx.toggleCoverage";

/**
 * A gutter icon, as an SVG: a bar, or for a failure a cross, in `color`; when `stale`, the bar hatched, stripes of the
 * colour across it, and the cross faded, for marks from before the file was edited.
 */
function icon(color: string, cross = false, stale = false): vscode.Uri {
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
function lineDecoration(svgColor: string, color: string, stale = false): vscode.TextEditorDecorationType {
  return vscode.window.createTextEditorDecorationType({
    gutterIconPath: icon(svgColor, false, stale),
    gutterIconSize: "contain",
    overviewRulerColor: new vscode.ThemeColor(color),
    overviewRulerLane: vscode.OverviewRulerLane.Left,
    rangeBehavior: vscode.DecorationRangeBehavior.ClosedClosed
  });
}

/** The decorations of the marks, fresh or stale: a bar for each state of a line, and the cross where a test failed. */
interface MarkDecorations {
  lines: Record<LineState, vscode.TextEditorDecorationType>;
  failure: vscode.TextEditorDecorationType;
}

function markDecorations(stale: boolean): MarkDecorations {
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
const staleHover = new vscode.MarkdownString(
  "**Hatched coverage mark**: what the tests ran before this file was edited, moved with the text. It's redrawn when the " +
    "next run reports the file, as live tests' run does on save. Green: only passing tests ran the line; red: a failing test " +
    "did; grey: no test did."
);

/**
 * The coverage marks (see `testCoverage.ts`): a green bar beside each line only passing tests ran, a red one beside each
 * line a failing test ran, a grey one beside each line that can run and no test ran, and a red cross where a test
 * failed, with the failure on hover. They are drawn from what the last runs that recorded coverage reported, from the
 * Testing view or live mode. Once a file is edited, its marks are stale: they are kept as they were last drawn, moved
 * with each edit (`shiftedMarks`), and drawn hatched, saying so on hover, until a run reports the file again and they
 * are drawn afresh.
 */
export class CoverageView implements vscode.Disposable {
  private readonly fresh = markDecorations(false);
  private readonly stale = markDecorations(true);
  private readonly disposables: vscode.Disposable[] = [];
  /** The marks last drawn fresh in each file, by its path, which an edit makes stale. */
  private readonly lastDrawn = new Map<string, FileMarks>();
  /** The stale marks of each file edited since a run last reported it, moved with its edits. */
  private readonly staleMarks = new Map<string, FileMarks>();
  private hidden = false;
  private renderTimer: NodeJS.Timeout | undefined;

  constructor(readonly model: CoverageModel) {
    this.disposables.push(
      ...Object.values(this.fresh.lines),
      this.fresh.failure,
      ...Object.values(this.stale.lines),
      this.stale.failure,
      vscode.window.onDidChangeVisibleTextEditors(() => this.render()),
      vscode.workspace.onDidChangeTextDocument((event) => this.edited(event)),
      vscode.commands.registerCommand(COMMAND_TOGGLE_COVERAGE, () => {
        this.hidden = !this.hidden;
        this.render();
      })
    );
  }

  dispose(): void {
    clearTimeout(this.renderTimer);
    this.disposables.forEach((disposable) => disposable.dispose());
  }

  /** Draws the marks again, a moment later, once for the several tests a run reports together; `files` are reported afresh. */
  changed(files: Iterable<string>): void {
    for (const file of files) {
      this.staleMarks.delete(file);
    }
    clearTimeout(this.renderTimer);
    this.renderTimer = setTimeout(() => this.render(), 50);
  }

  /** Takes every mark down, as when coverage is turned off. */
  clear(): void {
    this.model.clear();
    this.lastDrawn.clear();
    this.staleMarks.clear();
    this.render();
  }

  /** After an edit of a file: its marks are stale, moved with the edit, and drawn hatched. */
  private edited(event: vscode.TextDocumentChangeEvent): void {
    const file = event.document.uri.fsPath;
    const marks = this.staleMarks.get(file) ?? this.lastDrawn.get(file);
    if (event.contentChanges.length === 0 || !marks) {
      return;
    }
    const changes = event.contentChanges.map((change) => ({ startLine: change.range.start.line, endLine: change.range.end.line, text: change.text }));
    this.staleMarks.set(file, shiftedMarks(marks, changes));
    this.render(file);
  }

  /** Draws the marks in each visible editor, or in those of `only`'s file: hatched where the file is edited since. */
  private render(only?: string): void {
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
  private draw(editor: vscode.TextEditor, decorations: MarkDecorations, marks: FileMarks | undefined, isStale: boolean): void {
    const failedLines = new Set((marks?.failures ?? []).map((failure) => failure.line));
    const byState: Record<LineState, vscode.DecorationOptions[]> = { passed: [], failed: [], notRun: [] };
    for (const [line, state] of marks?.lines ?? []) {
      // A line a test failed at has its cross, not a bar.
      if (line < editor.document.lineCount && !failedLines.has(line)) {
        byState[state].push({ range: editor.document.lineAt(line).range, hoverMessage: isStale ? staleHover : undefined });
      }
    }
    for (const state of Object.keys(byState) as LineState[]) {
      editor.setDecorations(decorations.lines[state], byState[state]);
    }
    editor.setDecorations(
      decorations.failure,
      [...failedLines]
        .filter((line) => line < editor.document.lineCount)
        .map((line) => {
          const hover = new vscode.MarkdownString();
          for (const failure of (marks?.failures ?? []).filter((each) => each.line === line)) {
            hover.appendMarkdown(`**${failure.test}** failed here${isStale ? ", before this file was edited" : ""}\n\n`);
            hover.appendCodeblock(failure.message, "text");
          }
          return { range: editor.document.lineAt(line).range, hoverMessage: isStale ? [hover, staleHover] : hover };
        })
    );
  }
}
