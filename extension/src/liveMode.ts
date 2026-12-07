import { randomUUID } from "crypto";
import * as fs from "fs";
import * as os from "os";
import * as path from "path";
import * as vscode from "vscode";
import { LanguageClient } from "vscode-languageclient/node";
import { DbgHit, HitReader, parseHit } from "./dbgValues";
import { DbgView } from "./dbgView";
import { EnteredReport, parseChannelLine } from "./entered";
import { EnteredView } from "./enteredView";
import { isOn, LiveInfo, liveArguments, LiveShow, LiveTarget, liveTestArguments, LiveTests, packageDirectoryOf, Row, rowsOf, targetOf, taskName, testsOn, testsSubjectOf } from "./live";
import { watchTask } from "./liveTask";
import { ContinuousRun, TestExplorer } from "./testController";
import { liveTestLine } from "./tests";
import { servedAddress } from "./timelineClient";

/** The command that starts live mode for the active file's script or package. */
export const COMMAND_START_LIVE = "nanyx.startLiveMode";

/** The command that stops live mode for every script and package, and every live task. */
export const COMMAND_STOP_LIVE = "nanyx.stopLiveMode";

/** The context key that says whether live mode is on for the active file, which picks the Live mode view's button. */
const contextOn = "nanyx.liveModeOn";

/** The command that switches a live run between showing its `dbg`s' values and every value (`nanyx.live.show`). */
export const COMMAND_TOGGLE_SHOW = "nanyx.toggleShowValues";

/** The command that brings the terminal of the active file's live task to the front. */
export const COMMAND_SHOW_OUTPUT = "nanyx.showLiveOutput";

/** Where the user's choices are kept, by target, in the workspace's state. */
const settingsKey = "nanyx.liveMode";

/** How often a live run's `dbg` file is read for what it has written since. */
const readEvery = 200;

/**
 * The key of live mode's task for the tests of `subject`, a file, or a script or package whose task runs what a change
 * reaches, apart from a script's run's, whose key is its path.
 */
const testsKey = (subject: string) => `tests:${subject}`;

/** A task of live mode: the task, its running execution once it has started, and whether live mode is stopping it. */
interface LiveTask {
  name: string;
  /** The script or package it is live mode's for. */
  target: LiveTarget;
  execution?: vscode.TaskExecution;
  /** Set when live mode stops it itself, and live mode isn't to be turned off for its target when it ends. */
  stopping: boolean;
  /** What to do once it has ended. */
  ended: () => void;
}

/**
 * Live mode (see `live.ts`): for a script or a package, a task, "Nanyx live: <name>", that runs `nanyx run --watch`
 * with its files in memory and no input, which re-runs it on every save, its output in the task's terminal and its
 * `dbg`s shown in the editor as each run writes them; and while a file of it has tests, a task, "Nanyx live tests:
 * <file>", that runs them with `nanyx test --watch`, in the Testing view. It is on only where the user started it, with
 * **Nanyx: Start live mode** or the Live mode view in the Nanyx sidebar, for the active file's script or package, which
 * brings the terminal of one that is on already to the front; **Nanyx: Stop live mode** stops every live task. The
 * tasks are VS Code's own, so **Tasks: Terminate Task** stops one, and stopping one turns live mode off for its script
 * or package. Live mode the workspace remembers as on starts its task again when the workspace opens. With
 * `nanyx.live.show` set to `every`, which the view's row and **Nanyx: Toggle showing every value** switch, a run shows
 * every value its code binds or gives, and once it ends fades every function of its own files it didn't enter (see
 * `enteredView.ts`), until live mode stops or a run shows only `dbg`s.
 */
export class LiveMode implements vscode.Disposable, vscode.TreeDataProvider<Row> {
  private readonly changed = new vscode.EventEmitter<void>();
  readonly onDidChangeTreeData = this.changed.event;
  private readonly infos = new Map<string, LiveInfo>();
  /** The live tasks, by their target's key for a run's, and by `testsKey` for a file's tests'. */
  private readonly tasks = new Map<string, LiveTask>();
  private readonly lastTests = new Map<string, { passed: number; failed: number }>();
  /** The continuous runs of the Testing view that live mode's tasks serve, by what each task runs (see `runContinuously`). */
  private readonly continuous = new Map<string, ContinuousRun>();
  /** Whether the tests' task ran what a change reaches, as last asked (see `runsImpacted`), for the view to say. */
  private impactedKnown = false;
  private readonly disposables: vscode.Disposable[] = [];
  private view: vscode.TreeView<Row> | undefined;
  private restored = false;

  constructor(
    private readonly state: vscode.Memento,
    private readonly compiler: () => string | undefined,
    private readonly client: () => LanguageClient | undefined,
    private readonly dbg: DbgView,
    private readonly entered: EnteredView,
    private readonly tests: TestExplorer,
    private readonly servedAt: (address: string, directory: string) => void
  ) {
    this.view = vscode.window.createTreeView("nanyx.live", { treeDataProvider: this });
    this.tests.serveContinuousRuns((root, continuous, token) => this.runContinuously(root, continuous, token));
    this.disposables.push(
      this.changed,
      this.view,
      vscode.commands.registerCommand(COMMAND_START_LIVE, () => this.start()),
      vscode.commands.registerCommand(COMMAND_STOP_LIVE, () => this.stop()),
      this.changed.event(() => void this.updateContext()),
      vscode.commands.registerCommand(COMMAND_TOGGLE_SHOW, () => this.toggleShow()),
      vscode.commands.registerCommand(COMMAND_SHOW_OUTPUT, () => this.showTerminal()),
      vscode.workspace.onDidChangeConfiguration((event) => event.affectsConfiguration("nanyx.live.show") && this.changed.fire()),
      vscode.window.onDidChangeActiveTextEditor(() => void this.refresh()),
      vscode.workspace.onDidSaveTextDocument((document) => void this.saved(document)),
      vscode.tasks.onDidEndTask((event) => this.taskEnded(event.execution))
    );
    void this.refresh();
  }

  dispose(): void {
    this.tasks.forEach((task) => {
      task.stopping = true;
      task.execution?.terminate();
    });
    this.disposables.forEach((disposable) => disposable.dispose());
  }

  /**
   * Starts the task of each script and package the workspace remembers live mode as on for, once, when there is a
   * compiler to run: the extension calls it each time it has found one.
   */
  restore(): void {
    if (this.restored || !this.compiler()) {
      return;
    }
    this.restored = true;
    for (const [key, on] of Object.entries(this.state.get<Record<string, boolean>>(settingsKey, {}))) {
      if (on && fs.existsSync(key)) {
        const target = targetOf(key, fs.statSync(key).isDirectory() ? key : undefined);
        void this.startRun(target, false);
      }
    }
  }

  /** The script or package of the active editor's file, if it is a Nanyx file on disk. */
  private activeTarget(): { target: LiveTarget; document: vscode.TextDocument } | undefined {
    const document = vscode.window.activeTextEditor?.document;
    if (!document || document.languageId !== "nanyx" || document.uri.scheme !== "file") {
      return undefined;
    }
    return { target: targetOf(document.fileName, packageDirectoryOf(document.fileName)), document };
  }

  private setting(target: LiveTarget): boolean | undefined {
    return this.state.get<Record<string, boolean>>(settingsKey, {})[target.key];
  }

  private async setSetting(target: LiveTarget, on: boolean): Promise<void> {
    const settings = { ...this.state.get<Record<string, boolean>>(settingsKey, {}) };
    if (on) {
      settings[target.key] = true;
    } else {
      delete settings[target.key];
    }
    await this.state.update(settingsKey, settings);
  }

  /** Asks the language server what the active file's entry point is, and shows it. */
  async refresh(): Promise<void> {
    await this.runsImpacted();
    const active = this.activeTarget();
    if (active) {
      const info = await this.infoOf(active.document);
      // A package's entry point is known from its `@entry` file: another of its files has none of its own.
      if (info && (active.target.kind === "script" || info.entry !== null)) {
        this.infos.set(active.target.key, info);
      }
    }
    this.changed.fire();
  }

  private async infoOf(document: vscode.TextDocument): Promise<LiveInfo | undefined> {
    const client = this.client();
    if (!client) {
      return undefined;
    }
    try {
      return await client.sendRequest<LiveInfo>("nanyx/liveMode", { textDocument: { uri: document.uri.toString() } });
    } catch {
      return undefined;
    }
  }

  getTreeItem(row: Row): vscode.TreeItem {
    const item = new vscode.TreeItem(row.label);
    item.description = row.description;
    item.tooltip = row.tooltip;
    if (row.label.startsWith("Live mode is")) {
      const on = row.label.endsWith("on");
      item.contextValue = on ? "liveOn" : "liveOff";
      item.iconPath = new vscode.ThemeIcon(on ? "pass-filled" : "circle-large-outline");
    } else if (row.label.startsWith("Shows ")) {
      item.contextValue = "showSwitch";
      item.iconPath = new vscode.ThemeIcon(row.label === "Shows every value" ? "eye" : "debug-console");
    }
    return item;
  }

  getChildren(row?: Row): Row[] {
    if (row) {
      return [];
    }
    const active = this.activeTarget();
    if (!active) {
      return [{ label: "Open a .nyx file", tooltip: "Live mode re-runs a script, or a package's @entry, on every save." }];
    }
    const info = this.infos.get(active.target.key);
    const setting = this.setting(active.target);
    const tests = this.testsOf(active.document.fileName);
    return rowsOf(active.target, info, isOn(info, setting), tests, testsOn(tests, setting), this.show());
  }

  /** What a live run shows (`nanyx.live.show`). */
  private show(): LiveShow {
    return vscode.workspace.getConfiguration("nanyx").get<LiveShow>("live.show", "dbg") === "every" ? "every" : "dbg";
  }

  /**
   * Switches what a live run shows, where the setting is set (the workspace's, or else the user's), and starts the
   * active file's script or package's task again, if live mode is on for it, to show it.
   */
  private async toggleShow(): Promise<void> {
    const configuration = vscode.workspace.getConfiguration("nanyx");
    const inWorkspace = configuration.inspect<LiveShow>("live.show")?.workspaceValue !== undefined;
    await configuration.update("live.show", this.show() === "every" ? "dbg" : "every", inWorkspace ? vscode.ConfigurationTarget.Workspace : vscode.ConfigurationTarget.Global);
    this.changed.fire();
    const active = this.activeTarget();
    const task = active && this.tasks.get(active.target.key);
    if (active && task) {
      await this.stopTask(task);
      void this.startRun(active.target, false);
    }
  }

  /** Sets the context key the Live mode view's Start and Stop buttons read: whether live mode is on for the active file. */
  private async updateContext(): Promise<void> {
    const active = this.activeTarget();
    const on = active !== undefined && this.setting(active.target) === true;
    await vscode.commands.executeCommand("setContext", contextOn, on);
  }

  /**
   * Starts live mode for the active file's script or package: its task, and its tests' if the file has tests, each
   * brought to the front if it is running already.
   */
  private async start(): Promise<void> {
    const active = this.activeTarget();
    if (!active) {
      void vscode.window.showInformationMessage("Live mode is for a .nyx file: open one first.");
      return;
    }
    await Promise.all([this.refresh(), this.tests.relist(active.document.fileName)]);
    const info = this.infos.get(active.target.key);
    const file = active.document.fileName;
    const tests = this.testsOf(file);
    const hasEntry = info !== undefined && info.entry !== null;
    const impacted = await this.runsImpacted();
    const anyTests = this.hasTests(active.target, file, impacted);
    if (!hasEntry && !anyTests) {
      void vscode.window.showInformationMessage(`${active.target.name} has no entry point or tests to run.`);
      return;
    }
    await this.setSetting(active.target, true);
    this.changed.fire();
    if (hasEntry) {
      await this.startRun(active.target, true);
    }
    if (anyTests) {
      await this.startTests(active.target, file, !hasEntry);
    }
  }

  /** Stops live mode for every script and package it is on for, and every live task but those continuous runs use. */
  private async stop(): Promise<void> {
    const settings = this.state.get<Record<string, boolean>>(settingsKey, {});
    const wasOn = Object.values(settings).filter((on) => on).length;
    // A tests task a continuous run of the Testing view is using goes on: the run's eye button stops it.
    const stopping = [...this.tasks].filter(([key]) => ![...this.continuous.keys()].some((subject) => key === testsKey(subject))).map(([, task]) => task);
    const running = stopping.length;
    await this.state.update(settingsKey, {});
    await Promise.all(stopping.map((task) => this.stopTask(task)));
    this.entered.clear("live");
    this.changed.fire();
    const stopped = running > 0 ? `, and ${running} task${running === 1 ? "" : "s"} stopped` : "";
    void vscode.window.showInformationMessage(
      wasOn + running === 0 ? "Live mode wasn't on anywhere." : `Live mode is off for ${wasOn === 1 ? "the 1 script or package" : `all ${wasOn} scripts and packages`} it was on for${stopped}.`
    );
  }

  /** Brings the terminal of the active file's live task, its run's or its tests', to the front. */
  private showTerminal(): void {
    const active = this.activeTarget();
    const task =
      active &&
      (this.tasks.get(active.target.key) ?? this.tasks.get(testsKey(active.document.fileName)) ?? this.tasks.get(testsKey(active.target.target)));
    if (!task) {
      void vscode.window.showInformationMessage("Live mode isn't on for this file: start it with Nanyx: Start live mode.");
      return;
    }
    this.reveal(task);
  }

  /** The terminal of `task`, brought to the front. */
  private reveal(task: LiveTask): void {
    vscode.window.terminals.find((terminal) => terminal.name === task.name || terminal.name.endsWith(task.name))?.show(true);
  }

  /**
   * The tests live mode runs for `file`, as the Testing view last listed them, and how its last live run of them went:
   * the whole script's or package's, when its task runs what a change reaches, as it did when last asked, or else the
   * file's own.
   */
  private testsOf(file: string): LiveTests {
    const target = targetOf(file, packageDirectoryOf(file));
    return this.impactedKnown
      ? { ...this.tests.testsOfRoot(target.target), last: this.lastTests.get(target.target), wholeTarget: true }
      : { ...this.tests.testsOf(file), last: this.lastTests.get(file) };
  }

  /**
   * Whether live mode's task for tests runs what a change reaches, of the whole script or package, as a compiler with
   * `nanyx test --impacted` can while runs record coverage (`nanyx.testing.coverage`), or else only the saved file's
   * own tests.
   */
  private async runsImpacted(): Promise<boolean> {
    const executable = this.compiler();
    this.impactedKnown = executable !== undefined && (await this.tests.runsImpacted(executable));
    return this.impactedKnown;
  }

  /** Whether live mode has tests to run for `file` of `target`: the file's own, or, with `impacted`, the whole target's. */
  private hasTests(target: LiveTarget, file: string, impacted: boolean): boolean {
    return (impacted ? this.tests.testsOfRoot(target.target) : this.tests.testsOf(file)).count > 0;
  }

  /**
   * After a save of a file of a script or package live mode is on for: starts its task, if it has an entry point now
   * and none is running, and the task of the file's tests, if it has tests now and none is running. A task running
   * already runs again itself.
   */
  private async saved(document: vscode.TextDocument): Promise<void> {
    if (document.languageId !== "nanyx" || document.uri.scheme !== "file") {
      return;
    }
    const target = targetOf(document.fileName, packageDirectoryOf(document.fileName));
    // Asked again, since the save may have changed what the entry point requires.
    const info = await this.infoOf(document);
    if (info && (target.kind === "script" || info.entry !== null)) {
      this.infos.set(target.key, info);
    }
    // The tests are listed again first, since the save may have added or removed some.
    await this.tests.relist(document.fileName);
    this.changed.fire();
    const setting = this.setting(target);
    if (isOn(this.infos.get(target.key), setting) && !this.tasks.has(target.key)) {
      await this.startRun(target, false);
    }
    // The tests a change reaches, of the whole script or package, which its task's watch finds itself; with an older
    // compiler, the file's own tests alone.
    const impacted = await this.runsImpacted();
    const subject = testsSubjectOf(target, document.fileName, impacted);
    if (setting === true && this.hasTests(target, document.fileName, impacted) && !this.tasks.has(testsKey(subject))) {
      await this.startTests(target, document.fileName, false);
    }
  }

  /**
   * Starts live mode's task for `target`, `nanyx run --watch`, and shows each run's `dbg`s as it writes them, its
   * terminal brought to the front if `reveal`; a task running already is brought to the front instead.
   */
  private async startRun(target: LiveTarget, reveal: boolean): Promise<void> {
    const running = this.tasks.get(target.key);
    if (running) {
      if (reveal) {
        this.reveal(running);
      }
      return;
    }
    const executable = this.compiler();
    if (!executable) {
      return;
    }
    const channel = path.join(os.tmpdir(), `nanyx-live-${randomUUID()}.jsonl`);
    // Each run writes the file anew, read from its start, its values replacing the run's before.
    let reader: HitReader | undefined;
    let dbgRun = 0;
    let report: EnteredReport = { functions: [], entered: [] };
    let reading: NodeJS.Timeout | undefined;
    const read = () => {
      const lines = reader?.readLines() ?? [];
      const hits = lines.map(parseHit).filter((hit): hit is DbgHit => hit !== undefined);
      if (hits.length > 0) {
        this.dbg.add(dbgRun, hits);
      }
      for (const line of lines.map(parseChannelLine)) {
        if (line?.kind === "function") {
          report.functions.push(line.function);
        } else if (line?.kind === "entered") {
          report.entered.push(line.entered);
        }
      }
    };
    const runEnded = () => {
      clearInterval(reading);
      reading = undefined;
      read();
      // The next run writes it anew, and its reader, which starts with it, mustn't read this run's lines first.
      fs.rmSync(channel, { force: true });
      // Once it has ended, what it didn't enter fades; a run that shows only `dbg`s lists no functions, and fades none.
      if (report.functions.length > 0) {
        this.entered.show("live", report);
      } else {
        this.entered.clear("live");
      }
    };
    const name = taskName(target);
    const task = watchTask(name, target.key, executable, liveArguments(target.target, channel, this.show()), target.directory, {
      started: () => {
        clearInterval(reading);
        dbgRun = this.dbg.beginRun();
        reader = new HitReader(channel);
        report = { functions: [], entered: [] };
        reading = setInterval(read, readEvery);
      },
      ended: runEnded,
      // A browser app's page is served, and the Timeline view reaches its timeline there.
      stderrLine: (line) => {
        const address = servedAddress(line);
        if (address !== undefined) this.servedAt(address, target.directory);
      }
    });
    const live: LiveTask = {
      name,
      target,
      stopping: false,
      ended: () => {
        clearInterval(reading);
        fs.rmSync(channel, { force: true });
      }
    };
    await this.execute(target.key, live, task, reveal);
  }

  /**
   * Starts live mode's task for the tests written in `file`, of `target`, `nanyx test --watch`, each run shown in the
   * Testing view, and its coverage in the editor when it records it, its terminal brought to the front if `reveal`.
   */
  private async startTests(target: LiveTarget, file: string, reveal: boolean): Promise<void> {
    // Asked first, so that nothing waits between seeing no task running and starting one. A compiler that records
    // coverage runs what a change reaches, of the whole script or package.
    const impacted = await this.runsImpacted();
    await this.startTestsTask(target, testsSubjectOf(target, file, impacted), impacted, impacted, reveal);
  }

  /**
   * Starts live mode's task for the tests of `subject`, of `target`: the whole script or package when `wholeTarget`, or
   * else a file, running what a change reaches when `impacted`. A task running already for them is kept, brought to the
   * front if `reveal`. Each run is a run of the Testing view: of the continuous run on, if there is one, or else live
   * mode's own.
   */
  private async startTestsTask(target: LiveTarget, subject: string, wholeTarget: boolean, impacted: boolean, reveal: boolean): Promise<void> {
    const executable = this.compiler();
    const running = this.tasks.get(testsKey(subject));
    if (running) {
      if (reveal) {
        this.reveal(running);
      }
      return;
    }
    if (!executable) {
      return;
    }
    const limit = vscode.workspace.getConfiguration("nanyx").get<number>("live.timeLimit", 10);
    const watch = this.tests.liveWatch(subject, wholeTarget, () => this.continuous.get(subject));
    const name = taskName(target, subject);
    const directory = wholeTarget ? target.directory : path.dirname(subject);
    const task = watchTask(name, testsKey(subject), executable, liveTestArguments(subject, limit, impacted, impacted), directory, {
      started: () => watch.started(),
      ended: () => {
        const counts = watch.ended();
        if (counts) {
          this.lastTests.set(subject, counts);
          this.changed.fire();
        }
      },
      stdoutLine: (line) => {
        watch.line(line);
        return liveTestLine(line);
      }
    });
    await this.execute(testsKey(subject), { name, target, stopping: false, ended: () => void watch.ended() }, task, reveal);
  }

  /**
   * Serves a continuous run of the Testing view, `continuous`, of the tests of `root`, a script or a package's
   * directory, until `token` is cancelled: with live mode's task for its tests, which runs once and then on each save,
   * started if none is running. It runs what a change reaches, or, with a compiler that can't tell, every test. Once the
   * continuous run ends, the task is stopped unless live mode is on for the script or package.
   */
  async runContinuously(root: string, continuous: ContinuousRun, token: vscode.CancellationToken): Promise<void> {
    const target = targetOf(root, fs.existsSync(root) && fs.statSync(root).isDirectory() ? root : undefined);
    const subject = target.target;
    this.continuous.set(subject, continuous);
    this.changed.fire();
    await this.startTestsTask(target, subject, true, await this.runsImpacted(), false);
    if (!token.isCancellationRequested) {
      await new Promise<void>((resolve) => {
        const cancelled = token.onCancellationRequested(() => {
          cancelled.dispose();
          resolve();
        });
      });
    }
    if (this.continuous.get(subject) === continuous) {
      this.continuous.delete(subject);
    }
    const task = this.tasks.get(testsKey(subject));
    if (task && this.setting(target) !== true) {
      await this.stopTask(task);
    }
    this.changed.fire();
  }

  /** Runs `task`, live mode's `live`, kept by `key`, its terminal brought to the front if `reveal`. */
  private async execute(key: string, live: LiveTask, task: vscode.Task, reveal: boolean): Promise<void> {
    this.tasks.set(key, live);
    try {
      live.execution = await vscode.tasks.executeTask(task);
    } catch (error) {
      this.tasks.delete(key);
      live.ended();
      void vscode.window.showErrorMessage(`Nanyx: live mode couldn't start ${live.name}: ${error instanceof Error ? error.message : String(error)}`);
      return;
    }
    if (reveal) {
      this.reveal(live);
    }
    this.changed.fire();
  }

  /** Stops `task`, as live mode does itself, so that live mode stays on for its target, and waits for it to end. */
  private async stopTask(task: LiveTask): Promise<void> {
    task.stopping = true;
    const ended = new Promise<void>((resolve) => {
      const listener = vscode.tasks.onDidEndTask((event) => {
        if (event.execution === task.execution) {
          listener.dispose();
          resolve();
        }
      });
    });
    task.execution?.terminate();
    if (task.execution) {
      await ended;
    }
  }

  /**
   * After a task has ended: if it is a live task, forgets it, and, unless live mode stopped it itself, turns live mode
   * off for its script or package, stopping its other task, and says so.
   */
  private taskEnded(execution: vscode.TaskExecution): void {
    const found = [...this.tasks.entries()].find(([, task]) => task.execution === execution);
    if (!found) {
      return;
    }
    const [key, task] = found;
    this.tasks.delete(key);
    task.ended();
    if (!task.stopping && this.setting(task.target) !== true) {
      // A task a continuous run started, which live mode isn't on for, ended by itself.
      void vscode.window.showInformationMessage(`Nanyx: ${task.name} stopped, and with it the continuous run of its tests.`);
    } else if (!task.stopping) {
      void this.setSetting(task.target, false);
      for (const other of [...this.tasks.values()].filter((other) => other.target.key === task.target.key)) {
        void this.stopTask(other);
      }
      this.entered.clear("live");
      void vscode.window.showInformationMessage(`Live mode is off for ${task.target.name}: ${task.name} was stopped.`);
    }
    this.changed.fire();
  }
}
