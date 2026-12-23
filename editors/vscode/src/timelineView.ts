import { randomBytes, randomUUID } from "crypto";
import * as fs from "fs";
import * as os from "os";
import * as path from "path";
import * as vscode from "vscode";
import { packageDirectoryOf } from "./live";
import { carriedStep, childrenOf, ModelNode, nodeOf, parseValue, PartRange, Steps, ValueTree, valueAt } from "./timeline";
import { commandLine, defaultAddress, replayFromStart, send } from "./timelineClient";

export const COMMAND_SET_TIMELINE_ADDRESS = "nanyx.timeline.setAddress";
export const COMMAND_REPLAY_FROM_START = "nanyx.timeline.replayFromStart";
export const COMMAND_SAVE_TIMELINE = "nanyx.timeline.save";
export const COMMAND_DEBUG_UPDATE = "nanyx.timeline.debugUpdate";

/** How often the view asks the app how many steps it has, while it follows it. */
const followEvery = 500;

/** A row of the model's tree: a part of the model, or a group of a long value's parts. */
type Row = { kind: "node"; node: ModelNode } | { kind: "range"; range: PartRange; parent: ModelNode };

/** What the webview is told: the steps, the selected one, whether the app is paused, and what the view says of it. */
interface ViewState {
  type: "state";
  steps: { number: number; message: string }[];
  selected: number | undefined;
  paused: boolean;
  status: string;
}

/** What the webview tells the view: a step chosen, or a button pressed. */
type ViewMessage = { type: "choose"; step: number } | { type: "pause" } | { type: "resume" } | { type: "resumeFrom" } | { type: "replayFromStart" } | { type: "save" } | { type: "debugUpdate" };

/**
 * The Timeline view (#3777), in the Run and Debug sidebar, for a browser app `nanyx run` serves, or live mode's task: a
 * slider with a mark for each step, the list of messages, and **Pause**, **Resume**, **Resume from here**, **Replay
 * from start** and **Save**, which saves the timeline to a file for `nanyx run --replay` to open, in a webview; and the **Timeline model** view, the selected step's model as a tree, drawn as the debugger's Variables view
 * draws a value, with the parts that differ from the step before marked. Choosing a step pauses the app showing it, in
 * its page. While the app runs, the view follows it, its newest step selected. It reaches the app's page, which keeps
 * the timeline, through the server (see `timelineClient.ts`), at the address the `nanyx.timeline.address` setting gives,
 * or else the one live mode's task said it serves at, or else the browser host's. **Debug this update** runs the
 * selected step's update under the debugger, given the model before it and its message (`nanyx run --debug --step`).
 */
export class TimelineView implements vscode.WebviewViewProvider, vscode.TreeDataProvider<Row>, vscode.Disposable {
  private readonly changedTree = new vscode.EventEmitter<Row | undefined>();
  readonly onDidChangeTreeData = this.changedTree.event;
  private readonly disposables: vscode.Disposable[] = [];
  private readonly steps = new Steps();
  /** The models asked for, by step, as `dbg` writes them read back as trees. */
  private readonly models = new Map<number, ValueTree>();
  private webview: vscode.WebviewView | undefined;
  private following: NodeJS.Timeout | undefined;
  private status = "";
  /** The address live mode's task said it serves an app at, if it said one, and the app's directory. */
  private served: string | undefined;
  private servedFrom: string | undefined;
  /** Whether a round of following is under way, and the step a choice waits to show once the one before is answered. */
  private busy = false;
  private wanted: number | undefined;

  constructor() {
    this.disposables.push(
      this.changedTree,
      vscode.window.registerWebviewViewProvider("nanyx.timeline", this),
      vscode.window.registerTreeDataProvider("nanyx.timelineModel", this),
      vscode.commands.registerCommand(COMMAND_SET_TIMELINE_ADDRESS, () => this.askAddress()),
      vscode.commands.registerCommand(COMMAND_REPLAY_FROM_START, () => this.replayFromStart()),
      vscode.commands.registerCommand(COMMAND_SAVE_TIMELINE, () => this.save()),
      vscode.commands.registerCommand(COMMAND_DEBUG_UPDATE, () => this.debugUpdate()),
      vscode.workspace.onDidChangeConfiguration((event) => event.affectsConfiguration("nanyx.timeline.address") && this.restart())
    );
  }

  dispose(): void {
    this.stopFollowing();
    this.disposables.forEach((disposable) => disposable.dispose());
  }

  /**
   * Live mode's task says it serves the app in `directory` at `address`, which the view reaches unless the setting names
   * another.
   */
  servedAt(address: string, directory: string): void {
    this.servedFrom = directory;
    if (this.served !== address) {
      this.served = address;
      this.restart();
    }
  }

  /** The address of the app the view reaches. */
  private get address(): string {
    const configured = vscode.workspace.getConfiguration("nanyx").get<string>("timeline.address", "").trim();
    return configured || this.served || defaultAddress;
  }

  resolveWebviewView(view: vscode.WebviewView): void {
    this.webview = view;
    view.webview.options = { enableScripts: true };
    view.webview.html = this.html();
    view.webview.onDidReceiveMessage((message: ViewMessage) => void this.received(message));
    view.onDidChangeVisibility(() => (view.visible ? this.startFollowing() : this.stopFollowing()));
    view.onDidDispose(() => {
      this.stopFollowing();
      this.webview = undefined;
    });
    if (view.visible) this.startFollowing();
  }

  /** Forgets what the view knows of the app, and asks again, as when the address changes. */
  private restart(): void {
    this.steps.clear();
    this.models.clear();
    this.status = "";
    this.render();
    void this.follow();
  }

  private startFollowing(): void {
    if (this.following === undefined) {
      this.following = setInterval(() => void this.follow(), followEvery);
      void this.follow();
    }
  }

  private stopFollowing(): void {
    if (this.following !== undefined) {
      clearInterval(this.following);
      this.following = undefined;
    }
  }

  /** Sends the command `name` for `step`, saying why it got no answer if it got none; gives the answer, if any. */
  private async ask(name: string, step?: number): Promise<string | undefined> {
    const answer = await send(this.address, commandLine(name, step));
    if (!answer.ok) {
      this.status = answer.reason;
      return undefined;
    }
    return answer.text;
  }

  /** While the app runs, takes the steps it has that the view doesn't, and selects its newest. */
  private async follow(): Promise<void> {
    if (this.busy) return;
    this.busy = true;
    try {
      if (this.wanted !== undefined) return await this.showWanted();
      if (this.steps.paused && this.steps.count > 0) return;
      const counted = await this.ask("count");
      if (counted === undefined) {
        this.steps.clear();
        this.models.clear();
        return this.render();
      }
      const count = Number(counted);
      if (!Number.isInteger(count)) return;
      const before = this.steps.count;
      const missing = this.steps.missing(count);
      if (this.steps.count < before) this.models.clear();
      const messages = [];
      for (const number of missing) {
        const message = await this.ask("message", number);
        if (message === undefined) return this.render();
        messages.push({ number, message });
      }
      this.steps.add(messages);
      this.status = this.steps.paused ? "Paused" : "Running";
      if (missing.length > 0 || this.models.size === 0) await this.loadModels();
      this.render();
    } finally {
      this.busy = false;
    }
  }

  /** Asks for the selected step's model and the one before it, for the tree to mark what changed, if not asked already. */
  private async loadModels(): Promise<void> {
    const selected = this.steps.selected;
    if (selected === undefined) return;
    for (const number of [selected - 1, selected]) {
      if (number < 0 || this.models.has(number)) continue;
      const model = await this.ask("model", number);
      if (model === undefined) return;
      this.models.set(number, parseValue(model));
    }
    this.changedTree.fire(undefined);
  }

  /** Shows the step a choice waits on, in the page, and its model in the tree: the latest chosen, as the slider moves. */
  private async showWanted(): Promise<void> {
    while (this.wanted !== undefined) {
      const step = this.wanted;
      this.wanted = undefined;
      this.steps.choose(step);
      this.render();
      const shown = await this.ask("show", step);
      if (shown !== undefined) this.status = shown.startsWith("showing") ? `Paused, showing step ${step}` : shown;
      await this.loadModels();
      this.render();
    }
  }

  private async received(message: ViewMessage): Promise<void> {
    switch (message.type) {
      case "choose":
        this.wanted = message.step;
        if (!this.busy) {
          this.busy = true;
          try {
            await this.showWanted();
          } finally {
            this.busy = false;
          }
        }
        return;
      case "pause": {
        const answer = await this.ask("pause");
        if (answer !== undefined) {
          this.steps.pause();
          this.status = "Paused";
          await this.loadModels();
        }
        return this.render();
      }
      case "resume": {
        const answer = await this.ask("resume");
        if (answer !== undefined) {
          this.steps.resume();
          this.status = "Running";
        }
        this.render();
        return this.follow();
      }
      case "resumeFrom": {
        const step = this.steps.selected;
        if (step === undefined) return;
        const answer = await this.ask("resumeFrom", step);
        if (answer !== undefined) {
          this.steps.resumeFrom(step);
          [...this.models.keys()].filter((number) => number > step).forEach((number) => this.models.delete(number));
          this.status = answer.startsWith("resumed") ? `Running from step ${step}` : answer;
        }
        this.render();
        return this.follow();
      }
      case "replayFromStart":
        return this.replayFromStart();
      case "save":
        return this.save();
      case "debugUpdate":
        return this.debugUpdate();
    }
  }

  /**
   * Saves the app's timeline to a file the user chooses: its messages and what their effects were answered with, as the
   * page writes them, with the shape hashes of its build (#3779). `nanyx run --replay <file>` opens it, replaying the
   * messages from the first model and pausing at the last step.
   */
  private async save(): Promise<void> {
    const answer = await send(this.address, commandLine("save"));
    if (!answer.ok || !answer.text.startsWith("{")) {
      this.status = answer.ok ? answer.text : answer.reason;
      return this.render();
    }
    const folder = vscode.workspace.workspaceFolders?.[0]?.uri;
    const uri = await vscode.window.showSaveDialog({
      defaultUri: folder ? vscode.Uri.joinPath(folder, "timeline.nyxtimeline") : undefined,
      filters: { "Nanyx timeline": ["nyxtimeline"] },
      title: "Save the app's timeline"
    });
    if (uri === undefined) return;
    await vscode.workspace.fs.writeFile(uri, Buffer.from(answer.text, "utf8"));
    this.status = `Saved the timeline to ${vscode.workspace.asRelativePath(uri)}: nanyx run --replay opens it`;
    this.render();
  }

  /**
   * Runs the selected step's update under the debugger: asks the page for the step, the model before it and its message
   * as `browser.carry` writes them and what its effects were answered with, writes it to a file, and starts a `nanyx`
   * session that debugs it, of the app live mode serves, or else the active file's package.
   */
  private async debugUpdate(): Promise<void> {
    const step = this.steps.selected;
    if (step === undefined || step === 0) {
      void vscode.window.showInformationMessage("Nanyx: choose a step after the first in the Timeline view: the first has no update to debug.");
      return;
    }
    const answer = await this.ask("carry", step);
    if (answer === undefined) {
      void vscode.window.showErrorMessage(`Nanyx: step ${step} can't be debugged: ${this.status}`);
      return this.render();
    }
    const carried = carriedStep(answer);
    if (!carried.ok) {
      void vscode.window.showErrorMessage(`Nanyx: step ${step} can't be debugged: ${carried.reason}`);
      return;
    }
    const active = vscode.window.activeTextEditor?.document;
    const program = this.servedFrom ?? (active?.languageId === "nanyx" && active.uri.scheme === "file" ? packageDirectoryOf(active.fileName) : undefined);
    if (program === undefined) {
      void vscode.window.showErrorMessage("Nanyx: open a file of the app's package, or serve it with live mode, to debug its update.");
      return;
    }
    const file = path.join(os.tmpdir(), `nanyx-step-${randomUUID()}.txt`);
    fs.writeFileSync(file, carried.text);
    await vscode.debug.startDebugging(vscode.workspace.getWorkspaceFolder(vscode.Uri.file(program)), {
      type: "nanyx",
      request: "launch",
      name: `Debug update ${step}`,
      program,
      step: file
    });
  }

  /**
   * Has the app's page reload, replaying its messages from the first model in the build it has now, as after fixing a bug in its
   * `update`: the model it keeps across a reload is otherwise the one the bug made. The timeline starts again.
   */
  private async replayFromStart(): Promise<void> {
    const answer = await replayFromStart(this.address);
    if (!answer.ok) {
      this.status = answer.reason;
      return this.render();
    }
    this.restart();
    this.status = "Replaying from the start";
    this.render();
  }

  private async askAddress(): Promise<void> {
    const address = await vscode.window.showInputBox({
      prompt: "The address nanyx run serves the app at",
      value: this.address,
      validateInput: (value) => (/^https?:\/\/\S+$/.test(value.trim()) ? undefined : "An address, as http://localhost:3000/")
    });
    if (address !== undefined) {
      await vscode.workspace.getConfiguration("nanyx").update("timeline.address", address.trim(), vscode.ConfigurationTarget.Workspace);
    }
  }

  /** Tells the webview the state, and the tree that the selected step changed. */
  private render(): void {
    const state: ViewState = {
      type: "state",
      steps: this.steps.all.map((step) => ({ number: step.number, message: step.message })),
      selected: this.steps.selected,
      paused: this.steps.paused,
      status: this.status
    };
    void this.webview?.webview.postMessage(state);
    this.changedTree.fire(undefined);
  }

  getTreeItem(row: Row): vscode.TreeItem {
    if (row.kind === "range") {
      const item = new vscode.TreeItem(`[${row.range.start}..${row.range.end - 1}]`, vscode.TreeItemCollapsibleState.Collapsed);
      item.id = row.range.path;
      if (row.range.changedInside) item.iconPath = new vscode.ThemeIcon("circle-small-filled", new vscode.ThemeColor("gitDecoration.modifiedResourceForeground"));
      return item;
    }
    const node = row.node;
    const item = new vscode.TreeItem(node.name, node.value.parts.length > 0 ? vscode.TreeItemCollapsibleState.Collapsed : vscode.TreeItemCollapsibleState.None);
    item.id = node.path;
    item.description = node.value.text.replace(/\r?\n/g, " ");
    item.tooltip = new vscode.MarkdownString().appendCodeblock(node.value.text, "nanyx");
    if (node.change === "changed" || node.change === "added") {
      item.iconPath = new vscode.ThemeIcon(node.change === "added" ? "diff-added" : "diff-modified", new vscode.ThemeColor("gitDecoration.modifiedResourceForeground"));
      item.tooltip.appendMarkdown(node.change === "added" ? "\n\nNot in the step before" : "\n\nChanged since the step before");
    } else if (node.changedInside) {
      item.iconPath = new vscode.ThemeIcon("circle-small-filled", new vscode.ThemeColor("gitDecoration.modifiedResourceForeground"));
    }
    return item;
  }

  getChildren(row?: Row): Row[] {
    const selected = this.steps.selected;
    const model = selected === undefined ? undefined : this.models.get(selected);
    if (selected === undefined || model === undefined) return [];
    const before = this.models.get(selected - 1);
    const firstStep = selected === 0;
    const toRows = (parent: ModelNode, children: (ModelNode | PartRange)[]): Row[] =>
      children.map((child) => ("start" in child ? { kind: "range", range: child, parent } : { kind: "node", node: child }));
    if (row === undefined) {
      const root = nodeOf("model", "", model, before, firstStep);
      // A model with parts is shown by its parts; one without, by itself.
      return root.value.parts.length > 0 ? toRows(root, childrenOf(root, before, firstStep)) : [{ kind: "node", node: { ...root, name: `step ${selected}` } }];
    }
    if (row.kind === "range") {
      return toRows(row.parent, childrenOf(row.parent, valueAt(before, row.parent.path), firstStep, row.range));
    }
    return toRows(row.node, childrenOf(row.node, valueAt(before, row.node.path), firstStep));
  }

  private html(): string {
    const nonce = randomBytes(16).toString("base64");
    return `<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="UTF-8">
<meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'; script-src 'nonce-${nonce}';">
<style>
  body { padding: 0 8px; color: var(--vscode-foreground); font-family: var(--vscode-font-family); font-size: var(--vscode-font-size); }
  .buttons { display: flex; gap: 4px; margin: 6px 0; flex-wrap: wrap; }
  button { color: var(--vscode-button-foreground); background: var(--vscode-button-background); border: none; padding: 3px 8px; cursor: pointer; }
  button:hover { background: var(--vscode-button-hoverBackground); }
  button:disabled { opacity: 0.5; cursor: default; }
  #status { color: var(--vscode-descriptionForeground); margin: 4px 0; }
  input[type=range] { width: 100%; margin: 4px 0 0 0; }
  #marks { position: relative; height: 6px; margin: 0 7px 6px 7px; }
  #marks span { position: absolute; top: 0; width: 1px; height: 6px; background: var(--vscode-descriptionForeground); }
  ol { list-style: none; padding: 0; margin: 0; font-family: var(--vscode-editor-font-family); }
  li { padding: 1px 4px; cursor: pointer; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
  li:hover { background: var(--vscode-list-hoverBackground); }
  li.selected { background: var(--vscode-list-activeSelectionBackground); color: var(--vscode-list-activeSelectionForeground); }
  li .number { color: var(--vscode-descriptionForeground); display: inline-block; min-width: 3em; }
</style>
</head>
<body>
<div class="buttons">
  <button id="pause">Pause</button>
  <button id="resume">Resume</button>
  <button id="resumeFrom">Resume from here</button>
  <button id="replayFromStart" title="Reload the app, replaying its messages from the first model">Replay from start</button>
  <button id="save" title="Save the timeline to a file, which nanyx run --replay opens">Save</button>
  <button id="debugUpdate" title="Run the selected step's update under the debugger">Debug this update</button>
</div>
<div id="status"></div>
<input id="slider" type="range" min="0" max="0" value="0">
<div id="marks"></div>
<ol id="messages"></ol>
<script nonce="${nonce}">
  const vscode = acquireVsCodeApi();
  const slider = document.getElementById("slider");
  const marks = document.getElementById("marks");
  const list = document.getElementById("messages");
  const status = document.getElementById("status");
  const buttons = { pause: document.getElementById("pause"), resume: document.getElementById("resume"), resumeFrom: document.getElementById("resumeFrom"), replayFromStart: document.getElementById("replayFromStart"), debugUpdate: document.getElementById("debugUpdate"), save: document.getElementById("save") };
  let shown = { steps: [], selected: undefined, paused: false };
  for (const [type, button] of Object.entries(buttons)) button.addEventListener("click", () => vscode.postMessage({ type }));
  slider.addEventListener("input", () => vscode.postMessage({ type: "choose", step: Number(slider.value) }));
  list.addEventListener("click", (event) => {
    const row = event.target.closest("li");
    if (row) vscode.postMessage({ type: "choose", step: Number(row.dataset.step) });
  });
  window.addEventListener("message", ({ data }) => {
    if (data.type !== "state") return;
    const grew = data.steps.length !== shown.steps.length;
    shown = data;
    status.textContent = data.status || (data.steps.length === 0 ? "No app's timeline yet: serve a browser app with nanyx run and open it" : "");
    buttons.pause.disabled = data.paused || data.steps.length === 0;
    buttons.resume.disabled = !data.paused;
    buttons.resumeFrom.disabled = !data.paused || data.selected === undefined;
    buttons.replayFromStart.disabled = data.steps.length === 0;
    buttons.save.disabled = data.steps.length === 0;
    buttons.debugUpdate.disabled = data.selected === undefined || data.selected === 0;
    slider.max = String(Math.max(0, data.steps.length - 1));
    slider.disabled = data.steps.length === 0;
    if (data.selected !== undefined && document.activeElement !== slider) slider.value = String(data.selected);
    if (grew) {
      marks.replaceChildren(...data.steps.map((step, index) => {
        const mark = document.createElement("span");
        mark.style.left = data.steps.length > 1 ? (index / (data.steps.length - 1)) * 100 + "%" : "0";
        mark.title = step.message || "start";
        return mark;
      }));
      list.replaceChildren(...data.steps.map((step) => {
        const row = document.createElement("li");
        row.dataset.step = String(step.number);
        const number = document.createElement("span");
        number.className = "number";
        number.textContent = String(step.number);
        row.append(number, step.number === 0 ? "start" : step.message);
        row.title = step.number === 0 ? "start" : step.message;
        return row;
      }));
    }
    for (const row of list.children) row.classList.toggle("selected", Number(row.dataset.step) === data.selected);
    const selectedRow = list.querySelector("li.selected");
    if (selectedRow) selectedRow.scrollIntoView({ block: "nearest" });
  });
</script>
</body>
</html>`;
  }
}
