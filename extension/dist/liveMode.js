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
exports.LiveMode = exports.COMMAND_SHOW_OUTPUT = exports.COMMAND_TOGGLE_SHOW = exports.COMMAND_STOP_LIVE = exports.COMMAND_START_LIVE = void 0;
const crypto_1 = require("crypto");
const fs = __importStar(require("fs"));
const os = __importStar(require("os"));
const path = __importStar(require("path"));
const vscode = __importStar(require("vscode"));
const dbgValues_1 = require("./dbgValues");
const entered_1 = require("./entered");
const live_1 = require("./live");
const liveTask_1 = require("./liveTask");
const tests_1 = require("./tests");
/** The command that starts live mode for the active file's script or package. */
exports.COMMAND_START_LIVE = "nanyx.startLiveMode";
/** The command that stops live mode for every script and package, and every live task. */
exports.COMMAND_STOP_LIVE = "nanyx.stopLiveMode";
/** The context key that says whether live mode is on for the active file, which picks the Live mode view's button. */
const contextOn = "nanyx.liveModeOn";
/** The command that switches a live run between showing its `dbg`s' values and every value (`nanyx.live.show`). */
exports.COMMAND_TOGGLE_SHOW = "nanyx.toggleShowValues";
/** The command that brings the terminal of the active file's live task to the front. */
exports.COMMAND_SHOW_OUTPUT = "nanyx.showLiveOutput";
/** Where the user's choices are kept, by target, in the workspace's state. */
const settingsKey = "nanyx.liveMode";
/** How often a live run's `dbg` file is read for what it has written since. */
const readEvery = 200;
/** The key of live mode's task for the tests written in `file`, apart from a script's run's, whose key is its path. */
const testsKey = (file) => `tests:${file}`;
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
class LiveMode {
    constructor(state, compiler, client, dbg, entered, tests) {
        this.state = state;
        this.compiler = compiler;
        this.client = client;
        this.dbg = dbg;
        this.entered = entered;
        this.tests = tests;
        this.changed = new vscode.EventEmitter();
        this.onDidChangeTreeData = this.changed.event;
        this.infos = new Map();
        /** The live tasks, by their target's key for a run's, and by `testsKey` for a file's tests'. */
        this.tasks = new Map();
        this.lastTests = new Map();
        this.disposables = [];
        this.restored = false;
        this.view = vscode.window.createTreeView("nanyx.live", { treeDataProvider: this });
        this.disposables.push(this.changed, this.view, vscode.commands.registerCommand(exports.COMMAND_START_LIVE, () => this.start()), vscode.commands.registerCommand(exports.COMMAND_STOP_LIVE, () => this.stop()), this.changed.event(() => void this.updateContext()), vscode.commands.registerCommand(exports.COMMAND_TOGGLE_SHOW, () => this.toggleShow()), vscode.commands.registerCommand(exports.COMMAND_SHOW_OUTPUT, () => this.showTerminal()), vscode.workspace.onDidChangeConfiguration((event) => event.affectsConfiguration("nanyx.live.show") && this.changed.fire()), vscode.window.onDidChangeActiveTextEditor(() => void this.refresh()), vscode.workspace.onDidSaveTextDocument((document) => void this.saved(document)), vscode.tasks.onDidEndTask((event) => this.taskEnded(event.execution)));
        void this.refresh();
    }
    dispose() {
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
    restore() {
        if (this.restored || !this.compiler()) {
            return;
        }
        this.restored = true;
        for (const [key, on] of Object.entries(this.state.get(settingsKey, {}))) {
            if (on && fs.existsSync(key)) {
                const target = (0, live_1.targetOf)(key, fs.statSync(key).isDirectory() ? key : undefined);
                void this.startRun(target, false);
            }
        }
    }
    /** The script or package of the active editor's file, if it is a Nanyx file on disk. */
    activeTarget() {
        const document = vscode.window.activeTextEditor?.document;
        if (!document || document.languageId !== "nanyx" || document.uri.scheme !== "file") {
            return undefined;
        }
        return { target: (0, live_1.targetOf)(document.fileName, (0, live_1.packageDirectoryOf)(document.fileName)), document };
    }
    setting(target) {
        return this.state.get(settingsKey, {})[target.key];
    }
    async setSetting(target, on) {
        const settings = { ...this.state.get(settingsKey, {}) };
        if (on) {
            settings[target.key] = true;
        }
        else {
            delete settings[target.key];
        }
        await this.state.update(settingsKey, settings);
    }
    /** Asks the language server what the active file's entry point is, and shows it. */
    async refresh() {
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
    async infoOf(document) {
        const client = this.client();
        if (!client) {
            return undefined;
        }
        try {
            return await client.sendRequest("nanyx/liveMode", { textDocument: { uri: document.uri.toString() } });
        }
        catch {
            return undefined;
        }
    }
    getTreeItem(row) {
        const item = new vscode.TreeItem(row.label);
        item.description = row.description;
        item.tooltip = row.tooltip;
        if (row.label.startsWith("Live mode is")) {
            const on = row.label.endsWith("on");
            item.contextValue = on ? "liveOn" : "liveOff";
            item.iconPath = new vscode.ThemeIcon(on ? "pass-filled" : "circle-large-outline");
        }
        else if (row.label.startsWith("Shows ")) {
            item.contextValue = "showSwitch";
            item.iconPath = new vscode.ThemeIcon(row.label === "Shows every value" ? "eye" : "debug-console");
        }
        return item;
    }
    getChildren(row) {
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
        return (0, live_1.rowsOf)(active.target, info, (0, live_1.isOn)(info, setting), tests, (0, live_1.testsOn)(tests, setting), this.show());
    }
    /** What a live run shows (`nanyx.live.show`). */
    show() {
        return vscode.workspace.getConfiguration("nanyx").get("live.show", "dbg") === "every" ? "every" : "dbg";
    }
    /**
     * Switches what a live run shows, where the setting is set (the workspace's, or else the user's), and starts the
     * active file's script or package's task again, if live mode is on for it, to show it.
     */
    async toggleShow() {
        const configuration = vscode.workspace.getConfiguration("nanyx");
        const inWorkspace = configuration.inspect("live.show")?.workspaceValue !== undefined;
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
    async updateContext() {
        const active = this.activeTarget();
        const on = active !== undefined && this.setting(active.target) === true;
        await vscode.commands.executeCommand("setContext", contextOn, on);
    }
    /**
     * Starts live mode for the active file's script or package: its task, and its tests' if the file has tests, each
     * brought to the front if it is running already.
     */
    async start() {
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
        if (!hasEntry && tests.count === 0) {
            void vscode.window.showInformationMessage(`${active.target.name} has no entry point or tests to run.`);
            return;
        }
        await this.setSetting(active.target, true);
        this.changed.fire();
        if (hasEntry) {
            await this.startRun(active.target, true);
        }
        if (tests.count > 0) {
            await this.startTests(active.target, file, !hasEntry);
        }
    }
    /** Stops live mode for every script and package it is on for, and every live task. */
    async stop() {
        const settings = this.state.get(settingsKey, {});
        const wasOn = Object.values(settings).filter((on) => on).length;
        const running = this.tasks.size;
        await this.state.update(settingsKey, {});
        await Promise.all([...this.tasks.values()].map((task) => this.stopTask(task)));
        this.entered.clear("live");
        this.changed.fire();
        const stopped = running > 0 ? `, and ${running} task${running === 1 ? "" : "s"} stopped` : "";
        void vscode.window.showInformationMessage(wasOn + running === 0 ? "Live mode wasn't on anywhere." : `Live mode is off for ${wasOn === 1 ? "the 1 script or package" : `all ${wasOn} scripts and packages`} it was on for${stopped}.`);
    }
    /** Brings the terminal of the active file's live task, its run's or its tests', to the front. */
    showTerminal() {
        const active = this.activeTarget();
        const task = active && (this.tasks.get(active.target.key) ?? this.tasks.get(testsKey(active.document.fileName)));
        if (!task) {
            void vscode.window.showInformationMessage("Live mode isn't on for this file: start it with Nanyx: Start live mode.");
            return;
        }
        this.reveal(task);
    }
    /** The terminal of `task`, brought to the front. */
    reveal(task) {
        vscode.window.terminals.find((terminal) => terminal.name === task.name || terminal.name.endsWith(task.name))?.show(true);
    }
    /** The tests written in `file`, as the Testing view last listed them, and how its last live run of them went. */
    testsOf(file) {
        return { ...this.tests.testsOf(file), last: this.lastTests.get(file) };
    }
    /**
     * After a save of a file of a script or package live mode is on for: starts its task, if it has an entry point now
     * and none is running, and the task of the file's tests, if it has tests now and none is running. A task running
     * already runs again itself.
     */
    async saved(document) {
        if (document.languageId !== "nanyx" || document.uri.scheme !== "file") {
            return;
        }
        const target = (0, live_1.targetOf)(document.fileName, (0, live_1.packageDirectoryOf)(document.fileName));
        // Asked again, since the save may have changed what the entry point requires.
        const info = await this.infoOf(document);
        if (info && (target.kind === "script" || info.entry !== null)) {
            this.infos.set(target.key, info);
        }
        // The tests are listed again first, since the save may have added or removed some.
        await this.tests.relist(document.fileName);
        this.changed.fire();
        const setting = this.setting(target);
        if ((0, live_1.isOn)(this.infos.get(target.key), setting) && !this.tasks.has(target.key)) {
            await this.startRun(target, false);
        }
        // A file's own tests: the tests of the modules that import it aren't re-run (#3157).
        if ((0, live_1.testsOn)(this.testsOf(document.fileName), setting) && !this.tasks.has(testsKey(document.fileName))) {
            await this.startTests(target, document.fileName, false);
        }
    }
    /**
     * Starts live mode's task for `target`, `nanyx run --watch`, and shows each run's `dbg`s as it writes them, its
     * terminal brought to the front if `reveal`; a task running already is brought to the front instead.
     */
    async startRun(target, reveal) {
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
        const channel = path.join(os.tmpdir(), `nanyx-live-${(0, crypto_1.randomUUID)()}.jsonl`);
        // Each run writes the file anew, read from its start, its values replacing the run's before.
        let reader;
        let dbgRun = 0;
        let report = { functions: [], entered: [] };
        let reading;
        const read = () => {
            const lines = reader?.readLines() ?? [];
            const hits = lines.map(dbgValues_1.parseHit).filter((hit) => hit !== undefined);
            if (hits.length > 0) {
                this.dbg.add(dbgRun, hits);
            }
            for (const line of lines.map(entered_1.parseChannelLine)) {
                if (line?.kind === "function") {
                    report.functions.push(line.function);
                }
                else if (line?.kind === "entered") {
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
            }
            else {
                this.entered.clear("live");
            }
        };
        const name = (0, live_1.taskName)(target);
        const task = (0, liveTask_1.watchTask)(name, target.key, executable, (0, live_1.liveArguments)(target.target, channel, this.show()), target.directory, {
            started: () => {
                clearInterval(reading);
                dbgRun = this.dbg.beginRun();
                reader = new dbgValues_1.HitReader(channel);
                report = { functions: [], entered: [] };
                reading = setInterval(read, readEvery);
            },
            ended: runEnded
        });
        const live = {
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
     * Testing view, its terminal brought to the front if `reveal`.
     */
    async startTests(target, file, reveal) {
        const running = this.tasks.get(testsKey(file));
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
        const limit = vscode.workspace.getConfiguration("nanyx").get("live.timeLimit", 10);
        const watch = this.tests.liveWatch(file);
        const name = (0, live_1.taskName)(target, file);
        const task = (0, liveTask_1.watchTask)(name, testsKey(file), executable, (0, live_1.liveTestArguments)(file, limit), path.dirname(file), {
            started: () => watch.started(),
            ended: () => {
                const counts = watch.ended();
                if (counts) {
                    this.lastTests.set(file, counts);
                    this.changed.fire();
                }
            },
            stdoutLine: (line) => {
                watch.line(line);
                return (0, tests_1.liveTestLine)(line);
            }
        });
        await this.execute(testsKey(file), { name, target, stopping: false, ended: () => void watch.ended() }, task, reveal);
    }
    /** Runs `task`, live mode's `live`, kept by `key`, its terminal brought to the front if `reveal`. */
    async execute(key, live, task, reveal) {
        this.tasks.set(key, live);
        try {
            live.execution = await vscode.tasks.executeTask(task);
        }
        catch (error) {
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
    async stopTask(task) {
        task.stopping = true;
        const ended = new Promise((resolve) => {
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
    taskEnded(execution) {
        const found = [...this.tasks.entries()].find(([, task]) => task.execution === execution);
        if (!found) {
            return;
        }
        const [key, task] = found;
        this.tasks.delete(key);
        task.ended();
        if (!task.stopping) {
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
exports.LiveMode = LiveMode;
//# sourceMappingURL=liveMode.js.map