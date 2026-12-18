import * as fs from "fs";
import * as vscode from "vscode";
import { EnteredReport, FadedRange, fadedRanges } from "./entered";

/** Who fades the functions a run didn't enter: the picked trace's replay, or a live run that shows every value. */
export type FadeSource = "trace" | "live";

/**
 * Fades each function of the project's own files that a run didn't enter (see `entered.ts`), so that the code it went
 * through stands out: a trace's replay, until it is unpicked, and a live run that shows every value, until live mode
 * stops or a run shows only `dbg`s. The latest run to report replaces what another faded. It fades the code itself, as
 * the editor fades unused code, where values made stale by an edit fade only their ghost text (see `dbgView.ts`). A
 * file's fading is dropped once it is edited, as its ranges no longer hold; the next run fades it again.
 */
export class EnteredView implements vscode.Disposable {
  private readonly fade = vscode.window.createTextEditorDecorationType({ opacity: "0.45", rangeBehavior: vscode.DecorationRangeBehavior.ClosedClosed });
  private readonly disposables: vscode.Disposable[] = [];
  private source: FadeSource | undefined;
  private ranges = new Map<string, FadedRange[]>();

  constructor() {
    this.disposables.push(
      this.fade,
      vscode.window.onDidChangeVisibleTextEditors(() => this.renderAll()),
      vscode.workspace.onDidChangeTextDocument((event) => event.contentChanges.length > 0 && this.edited(event.document.uri.fsPath))
    );
  }

  dispose(): void {
    this.disposables.forEach((disposable) => disposable.dispose());
  }

  /** Fades what `report`, from `source`, says a run didn't enter, in place of what was faded before. */
  show(source: FadeSource, report: EnteredReport): void {
    this.source = source;
    this.ranges = fadedRanges(report, (file, line) => this.lineOf(file, line));
    this.renderAll();
  }

  /** Stops fading what `source` faded, if what is faded is its. */
  clear(source: FadeSource): void {
    if (this.source === source) {
      this.source = undefined;
      this.ranges = new Map();
      this.renderAll();
    }
  }

  /** The text of line `line`, from 1, of the file at `file`: its open document's, or else what is on disk. */
  private lineOf(file: string, line: number): string | undefined {
    const open = vscode.workspace.textDocuments.find((document) => document.uri.fsPath === file);
    if (open) {
      return line - 1 < open.lineCount ? open.lineAt(line - 1).text : undefined;
    }
    try {
      return fs.readFileSync(file, "utf8").split(/\r?\n/)[line - 1];
    } catch {
      return undefined;
    }
  }

  private edited(file: string): void {
    if (this.ranges.delete(file)) {
      this.renderAll();
    }
  }

  private renderAll(): void {
    for (const editor of vscode.window.visibleTextEditors) {
      const ranges = this.ranges.get(editor.document.uri.fsPath) ?? [];
      editor.setDecorations(
        this.fade,
        ranges.map((range) => new vscode.Range(range.startLine, range.startCharacter, range.endLine, range.endCharacter))
      );
    }
  }
}
