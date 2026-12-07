import * as vscode from "vscode";
import { CoverageModel, LineState } from "./testCoverage";

/** The command that shows or hides the coverage marks. */
export const COMMAND_TOGGLE_COVERAGE = "nanyx.toggleCoverage";

/** A gutter icon: a bar, or for a failure a cross, in `color`, as an SVG. */
function icon(color: string, cross = false): vscode.Uri {
  const shape = cross
    ? `<path d="M4 4 L12 12 M12 4 L4 12" stroke="${color}" stroke-width="2.5" stroke-linecap="round"/>`
    : `<rect x="6" y="0" width="4" height="16" fill="${color}"/>`;
  return vscode.Uri.parse(`data:image/svg+xml;utf8,${encodeURIComponent(`<svg xmlns="http://www.w3.org/2000/svg" width="16" height="16">${shape}</svg>`)}`);
}

/** The decoration of a line in `state`: a bar in the gutter, and a mark in the overview ruler of the colour `color`. */
function lineDecoration(svgColor: string, color: string): vscode.TextEditorDecorationType {
  return vscode.window.createTextEditorDecorationType({
    gutterIconPath: icon(svgColor),
    gutterIconSize: "contain",
    overviewRulerColor: new vscode.ThemeColor(color),
    overviewRulerLane: vscode.OverviewRulerLane.Left,
    rangeBehavior: vscode.DecorationRangeBehavior.ClosedClosed
  });
}

/**
 * The coverage marks (see `testCoverage.ts`): a green bar beside each line only passing tests ran, a red one beside each
 * line a failing test ran, a grey one beside each line that can run and no test ran, and a red cross where a test
 * failed, with the failure on hover. They are drawn from what the last runs that recorded coverage reported, from the
 * Testing view or live mode. Once a file is edited, its marks stay as they are drawn, which VS Code moves with the
 * text, until a run reports the file again and they are drawn afresh: drawn again from what the runs before said, they
 * would be on the lines as they were. So an editor that opens on an edited file has none until then.
 */
export class CoverageView implements vscode.Disposable {
  private readonly decorations: Record<LineState, vscode.TextEditorDecorationType> = {
    passed: lineDecoration("#3FB950", "nanyx.coveragePassed"),
    failed: lineDecoration("#F85149", "nanyx.coverageFailed"),
    notRun: lineDecoration("#8B949E80", "nanyx.coverageNotRun")
  };
  private readonly failure = vscode.window.createTextEditorDecorationType({
    gutterIconPath: icon("#F85149", true),
    gutterIconSize: "contain",
    overviewRulerColor: new vscode.ThemeColor("nanyx.coverageFailed"),
    overviewRulerLane: vscode.OverviewRulerLane.Left,
    rangeBehavior: vscode.DecorationRangeBehavior.ClosedClosed
  });
  private readonly disposables: vscode.Disposable[] = [];
  /** The files edited since a run last reported them, whose marks stay as VS Code has moved them. */
  private readonly edited = new Set<string>();
  /** The editors the marks are drawn in, which keep them, moved with the text, while their file is edited. */
  private readonly drawn = new WeakSet<vscode.TextEditor>();
  private hidden = false;
  private renderTimer: NodeJS.Timeout | undefined;

  constructor(readonly model: CoverageModel) {
    this.disposables.push(
      ...Object.values(this.decorations),
      this.failure,
      vscode.window.onDidChangeVisibleTextEditors(() => this.render()),
      vscode.workspace.onDidChangeTextDocument((event) => {
        if (event.contentChanges.length > 0) {
          this.edited.add(event.document.uri.fsPath);
        }
      }),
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
      this.edited.delete(file);
    }
    clearTimeout(this.renderTimer);
    this.renderTimer = setTimeout(() => this.render(), 50);
  }

  /** Takes every mark down, as when coverage is turned off. */
  clear(): void {
    this.model.clear();
    this.render();
  }

  private render(): void {
    for (const editor of vscode.window.visibleTextEditors) {
      const file = editor.document.uri.fsPath;
      // An edited file's marks stay as they are, where VS Code has moved them, until a run reports it again.
      if (!this.hidden && this.edited.has(file) && this.drawn.has(editor)) {
        continue;
      }
      const shown = !this.hidden && !this.edited.has(file);
      if (shown) {
        this.drawn.add(editor);
      } else {
        this.drawn.delete(editor);
      }
      const marks = shown ? this.model.marksOf(file) : { lines: new Map<number, LineState>(), failures: [] };
      const failedLines = new Set(marks.failures.map((failure) => failure.line));
      const byState: Record<LineState, vscode.Range[]> = { passed: [], failed: [], notRun: [] };
      for (const [line, state] of marks.lines) {
        // A line a test failed at has its cross, not a bar.
        if (line < editor.document.lineCount && !failedLines.has(line)) {
          byState[state].push(editor.document.lineAt(line).range);
        }
      }
      for (const state of Object.keys(byState) as LineState[]) {
        editor.setDecorations(this.decorations[state], byState[state]);
      }
      editor.setDecorations(
        this.failure,
        [...failedLines]
          .filter((line) => line < editor.document.lineCount)
          .map((line) => {
            const hover = new vscode.MarkdownString();
            for (const failure of marks.failures.filter((each) => each.line === line)) {
              hover.appendMarkdown(`**${failure.test}** failed here\n\n`);
              hover.appendCodeblock(failure.message, "text");
            }
            return { range: editor.document.lineAt(line).range, hoverMessage: hover };
          })
      );
    }
  }
}
