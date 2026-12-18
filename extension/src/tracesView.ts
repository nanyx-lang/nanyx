import { execFile, spawn } from "child_process";
import * as fs from "fs";
import * as path from "path";
import * as vscode from "vscode";
import { testHits } from "./dbgValues";
import { DbgView } from "./dbgView";
import { replayReport } from "./entered";
import { EnteredView } from "./enteredView";
import { FunctionsEvent, LineSplitter, parseLine } from "./tests";
import { listArguments, pinArguments, projectOf, replayArguments, StoredTrace, stoppedAt, Stopped, traceLabel, TracedFunction, tracedFunctions, traceProjects } from "./traces";

export const COMMAND_PICK_TRACE = "nanyx.traces.pick";
export const COMMAND_UNPICK_TRACE = "nanyx.traces.unpick";
export const COMMAND_PIN_TRACE = "nanyx.traces.pin";
export const COMMAND_UNPIN_TRACE = "nanyx.traces.unpin";
export const COMMAND_REFRESH_TRACES = "nanyx.traces.refresh";

/** A row of the view: a traced function, or one of its traces. */
type Item = { kind: "function"; traced: TracedFunction } | { kind: "trace"; trace: StoredTrace };

/**
 * The Traces view (#3199): the traces each project in the workspace keeps, a package's or a script's directory's at any
 * depth of its folders, by function, newest first. Picking one
 * replays it through the code as it is now (`nanyx traces replay`), showing every value it binds at the end of its line
 * as live mode does, and fading every function of the project's own files it didn't enter (see `enteredView.ts`), and
 * again at every save while it is picked; a call the trace doesn't have, where the replay stopped, is marked at its line.
 * Unpicking it clears its values and its mark and stops the fading. Pin and unpin are on each trace's row.
 */
export class TracesView implements vscode.TreeDataProvider<Item>, vscode.Disposable {
  private readonly changed = new vscode.EventEmitter<Item | undefined>();
  readonly onDidChangeTreeData = this.changed.event;
  private readonly disposables: vscode.Disposable[] = [];
  private readonly output = vscode.window.createOutputChannel("Nanyx traces");
  private readonly stoppedMark = vscode.window.createTextEditorDecorationType({
    after: { color: new vscode.ThemeColor("editorError.foreground"), margin: "0 0 0 2em", fontStyle: "italic" },
    isWholeLine: true,
    backgroundColor: new vscode.ThemeColor("diffEditor.removedLineBackground")
  });
  private functions: TracedFunction[] = [];
  private picked: StoredTrace | undefined;
  /** The run of the picked trace's latest replay, whose values unpicking clears. */
  private replayRun: number | undefined;
  private stopped: Stopped | undefined;

  constructor(
    private readonly compiler: () => string | undefined,
    private readonly dbg: DbgView,
    private readonly entered: EnteredView
  ) {
    const watcher = vscode.workspace.createFileSystemWatcher("**/.nanyx/traces/**/*.nyxtrace");
    this.disposables.push(
      this.changed,
      this.output,
      this.stoppedMark,
      watcher,
      watcher.onDidCreate(() => this.refresh()),
      watcher.onDidDelete(() => this.refresh()),
      vscode.window.registerTreeDataProvider("nanyx.traces", this),
      vscode.window.onDidChangeVisibleTextEditors(() => this.renderStopped()),
      vscode.workspace.onDidSaveTextDocument((document) => this.saved(document)),
      vscode.commands.registerCommand(COMMAND_REFRESH_TRACES, () => this.refresh()),
      vscode.commands.registerCommand(COMMAND_PICK_TRACE, (trace: StoredTrace) => this.pick(trace)),
      vscode.commands.registerCommand(COMMAND_UNPICK_TRACE, () => this.unpick()),
      vscode.commands.registerCommand(COMMAND_PIN_TRACE, (item: Item) => this.pin(item, true)),
      vscode.commands.registerCommand(COMMAND_UNPIN_TRACE, (item: Item) => this.pin(item, false))
    );
    this.refresh();
  }

  dispose(): void {
    this.disposables.forEach((disposable) => disposable.dispose());
  }

  getTreeItem(item: Item): vscode.TreeItem {
    if (item.kind === "function") {
      const row = new vscode.TreeItem(item.traced.function, vscode.TreeItemCollapsibleState.Expanded);
      // With traces of more than one project, each function says whose it is, from its workspace folder.
      const projects = new Set(this.functions.map((traced) => traced.project));
      row.description =
        projects.size > 1 ? `${item.traced.traces.length} · ${vscode.workspace.asRelativePath(item.traced.project)}` : `${item.traced.traces.length}`;
      row.iconPath = new vscode.ThemeIcon("symbol-function");
      return row;
    }
    const trace = item.trace;
    const row = new vscode.TreeItem(traceLabel(trace), vscode.TreeItemCollapsibleState.None);
    row.description = [trace.pinned ? "pinned" : "", this.picked?.path === trace.path ? "picked" : ""].filter((part) => part).join(", ");
    row.tooltip = trace.path;
    row.iconPath = new vscode.ThemeIcon(this.picked?.path === trace.path ? "debug-alt" : trace.pinned ? "pinned" : "history");
    row.contextValue = trace.pinned ? "pinnedTrace" : "trace";
    row.command = { command: COMMAND_PICK_TRACE, title: "Replay this trace", arguments: [trace] };
    return row;
  }

  getChildren(item?: Item): Item[] {
    if (!item) {
      return this.functions.map((traced) => ({ kind: "function", traced }));
    }
    return item.kind === "function" ? item.traced.traces.map((trace) => ({ kind: "trace", trace })) : [];
  }

  /** Lists again the traces of each project in the workspace that keeps any, at any depth of its folders. */
  private async refresh(): Promise<void> {
    const executable = this.compiler();
    if (!executable) {
      return;
    }
    const folders = (vscode.workspace.workspaceFolders ?? []).map((folder) => folder.uri.fsPath);
    // Without an exclude of its own, `findFiles` leaves out what `files.exclude` does.
    const traces = await vscode.workspace.findFiles("**/.nanyx/traces/**/*.nyxtrace");
    const projects = traceProjects(traces.map((trace) => trace.fsPath), folders);
    const lines = await Promise.all(projects.map((project) => this.run(executable, listArguments(), project)));
    this.functions = tracedFunctions(lines.flatMap((output) => output.split(/\r?\n/)));
    this.changed.fire(undefined);
  }

  /** What `nanyx` with `args` wrote to its standard output, run in `cwd`; nothing if it failed to start. */
  private run(executable: string, args: string[], cwd: string): Promise<string> {
    return new Promise((resolve) => execFile(executable, args, { cwd }, (_error, stdout) => resolve(stdout ?? "")));
  }

  private async pin(item: Item, pin: boolean): Promise<void> {
    const executable = this.compiler();
    if (executable && item?.kind === "trace") {
      await this.run(executable, pinArguments(item.trace.path, pin), projectOf(item.trace.path));
      await this.refresh();
    }
  }

  private async pick(trace: StoredTrace): Promise<void> {
    this.picked = trace;
    this.changed.fire(undefined);
    await this.replay();
  }

  private unpick(): void {
    this.picked = undefined;
    this.stopped = undefined;
    this.renderStopped();
    this.entered.clear("trace");
    if (this.replayRun !== undefined) {
      this.dbg.forgetRun(this.replayRun);
      this.replayRun = undefined;
    }
    this.changed.fire(undefined);
  }

  /** Replays the picked trace again when a file of its project is saved. */
  private saved(document: vscode.TextDocument): void {
    if (this.picked && document.fileName.startsWith(projectOf(this.picked.path) + path.sep)) {
      void this.replay();
    }
  }

  /** Replays the picked trace, showing its values, and marking where it stopped if it did. */
  private async replay(): Promise<void> {
    const executable = this.compiler();
    const trace = this.picked;
    if (!executable || !trace) {
      return;
    }
    const root = projectOf(trace.path);
    this.output.clear();
    this.output.appendLine(`▶ replaying ${trace.function}, ${traceLabel(trace)}`);
    const dbgRun = this.dbg.beginRun();
    this.replayRun = dbgRun;
    this.stopped = undefined;
    const lines = new LineSplitter();
    let functions: FunctionsEvent["functions"] = [];
    const handle = (line: string) => {
      const event = parseLine(line);
      if (event?.type === "functions") {
        functions = event.functions;
      }
      // A replay shows its values only while it is the picked trace's latest: unpicking, or a replay since, replaces it.
      if (event?.type !== "test" || this.replayRun !== dbgRun) {
        return;
      }
      this.dbg.add(dbgRun, testHits(root, event.dbg ?? []));
      this.entered.show("trace", replayReport(root, functions, event.entered ?? []));
      this.stopped = stoppedAt(event, root, (file) => file.startsWith(root + path.sep) && fs.existsSync(file));
      // What it printed, with a request's response, then how it ended.
      this.output.append(event.output ?? "");
      this.output.appendLine(event.outcome === "passed" ? "passed" : `${event.outcome}: ${event.failure?.message ?? ""}`);
    };
    await new Promise<void>((resolve) => {
      const process = spawn(executable, replayArguments(trace.path), { cwd: root, stdio: ["ignore", "pipe", "pipe"] });
      process.stdout?.setEncoding("utf8");
      process.stdout?.on("data", (chunk: string) => lines.push(chunk).forEach(handle));
      process.stderr?.setEncoding("utf8");
      process.stderr?.on("data", (chunk: string) => this.output.append(chunk));
      process.on("close", () => {
        lines.end().forEach(handle);
        resolve();
      });
      process.on("error", () => resolve());
    });
    this.renderStopped();
  }

  /** Marks the line a replay stopped at, as a call the trace doesn't have, in each editor showing its file. */
  private renderStopped(): void {
    for (const editor of vscode.window.visibleTextEditors) {
      const stopped = this.stopped;
      if (stopped && editor.document.uri.fsPath === stopped.file && stopped.line - 1 < editor.document.lineCount) {
        const line = editor.document.lineAt(stopped.line - 1);
        editor.setDecorations(this.stoppedMark, [
          { range: line.range, renderOptions: { after: { contentText: `not in the trace: ${stopped.message}` } } }
        ]);
      } else {
        editor.setDecorations(this.stoppedMark, []);
      }
    }
  }
}
