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
exports.LiveMode = exports.COMMAND_SHOW_OUTPUT = exports.COMMAND_TOGGLE_SHOW = exports.COMMAND_STOP_LIVE_TESTS = exports.COMMAND_START_LIVE_TESTS = exports.COMMAND_STOP_LIVE_RUN = exports.COMMAND_START_LIVE_RUN = exports.COMMAND_STOP_LIVE = exports.COMMAND_START_LIVE = void 0;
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
const timelineClient_1 = require("./timelineClient");
/** The command that starts live mode for the active file's script or package. */
exports.COMMAND_START_LIVE = "nanyx.startLiveMode";
/** The command that stops live mode for every script and package, and every live task. */
exports.COMMAND_STOP_LIVE = "nanyx.stopLiveMode";
/** The commands that start and stop one switch of live mode for the active file's script or package (see `LiveSwitch`). */
exports.COMMAND_START_LIVE_RUN = "nanyx.startLiveRun";
exports.COMMAND_STOP_LIVE_RUN = "nanyx.stopLiveRun";
exports.COMMAND_START_LIVE_TESTS = "nanyx.startLiveTests";
exports.COMMAND_STOP_LIVE_TESTS = "nanyx.stopLiveTests";
/** The context key that says whether live mode is on for the active file, which picks the Live mode view's button. */
const contextOn = "nanyx.liveModeOn";
/** The command that switches a live run between showing its `dbg`s' values and every value (`nanyx.live.show`). */
exports.COMMAND_TOGGLE_SHOW = "nanyx.toggleShowValues";
/** The command that brings the terminal of the active file's live task to the front. */
exports.COMMAND_SHOW_OUTPUT = "nanyx.showLiveOutput";
/** Where the user's choices are kept, each switch's by target, in the workspace's state. */
const settingsKeys = { run: "nanyx.liveRun", tests: "nanyx.liveTests" };
/** Where an older extension kept its one switch for both, which `migrate` turns into both. */
const oldSettingsKey = "nanyx.liveMode";
/** How often a live run's `dbg` file is read for what it has written since. */
const readEvery = 200;
/**
 * The key of live mode's task for the tests of `subject`, a file, or a script or package whose task runs what a change
 * reaches, apart from a script's run's, whose key is its path.
 */
const testsKey = (subject) => `tests:${subject}`;
/**
 * Live mode (see `live.ts`), two switches for a script or a package, each on only where the user turned it on and
 * remembered for the workspace on its own. Live run: a task, "Nanyx live: <name>", that runs `nanyx run --watch` with
 * its files in memory and no input, which re-runs it on every save, its output in the task's terminal and its `dbg`s
 * shown in the editor as each run writes them. Live tests: a task, "Nanyx live tests: <name>", that runs `nanyx test
 * --watch --impacted` on the whole script or package, in the Testing view, re-running what each save reaches (with a
 * compiler that can't tell, "Nanyx live tests: <file>", the saved file's tests). The Testing view's continuous run is
 * live tests' switch (see `runContinuously`). **Nanyx: Start live run** and **Start live tests**, and their Stops,
 * switch one for the active file's script or package; **Nanyx: Start live mode** starts both, and **Stop live mode**
 * stops every live task. The tasks are VS Code's own, so **Tasks: Terminate Task** stops one, which turns its own switch
 * off. With `nanyx.live.show` set to `every`, which the view's row and **Nanyx: Toggle showing every value** switch, a
 * run shows every value its code binds or gives, and once it ends fades every function of its own files it didn't
 * enter (see `enteredView.ts`), until live mode stops or a run shows only `dbg`s.
 */
class LiveMode {
    constructor(state, compiler, client, dbg, entered, tests, servedAt) {
        this.state = state;
        this.compiler = compiler;
        this.client = client;
        this.dbg = dbg;
        this.entered = entered;
        this.tests = tests;
        this.servedAt = servedAt;
        this.changed = new vscode.EventEmitter();
        this.onDidChangeTreeData = this.changed.event;
        this.infos = new Map();
        /** The live tasks, by their target's key for a run's, and by `testsKey` for a file's tests'. */
        this.tasks = new Map();
        this.lastTests = new Map();
        /**
         * The continuous runs of the Testing view that live mode's tasks serve, by what each task runs, each with what ends it
         * (see `runContinuously`).
         */
        this.continuous = new Map();
        /** Whether the tests' task ran what a change reaches, as last asked (see `runsImpacted`), for the view to say. */
        this.impactedKnown = false;
        this.disposables = [];
        this.restored = false;
        this.view = vscode.window.createTreeView("nanyx.live", { treeDataProvider: this });
        this.tests.serveContinuousRuns((root, continuous, token) => this.runContinuously(root, continuous, token));
        this.disposables.push(this.changed, this.view, vscode.commands.registerCommand(exports.COMMAND_START_LIVE, () => this.start()), vscode.commands.registerCommand(exports.COMMAND_STOP_LIVE, () => this.stop()), vscode.commands.registerCommand(exports.COMMAND_START_LIVE_RUN, () => this.startSwitch("run")), vscode.commands.registerCommand(exports.COMMAND_STOP_LIVE_RUN, () => this.stopSwitch("run")), vscode.commands.registerCommand(exports.COMMAND_START_LIVE_TESTS, () => this.startSwitch("tests")), vscode.commands.registerCommand(exports.COMMAND_STOP_LIVE_TESTS, () => this.stopSwitch("tests")), this.changed.event(() => void this.updateContext()), vscode.commands.registerCommand(exports.COMMAND_TOGGLE_SHOW, () => this.toggleShow()), vscode.commands.registerCommand(exports.COMMAND_SHOW_OUTPUT, () => this.showTerminal()), vscode.workspace.onDidChangeConfiguration((event) => event.affectsConfiguration("nanyx.live.show") && this.changed.fire()), vscode.window.onDidChangeActiveTextEditor(() => void this.refresh()), 
        // The Testing view lists a package's tests a moment after its file opens: what the view says of them follows.
        this.tests.onDidList(() => this.changed.fire()), vscode.workspace.onDidSaveTextDocument((document) => void this.saved(document)), vscode.tasks.onDidEndTask((event) => this.taskEnded(event.execution)));
        void this.migrate().then(() => this.refresh());
    }
    /** Turns the one switch an older extension kept for a script or package into both of its switches. */
    async migrate() {
        const old = this.state.get(oldSettingsKey);
        if (old === undefined) {
            return;
        }
        const migrated = (0, live_1.migratedSettings)(old, this.settings("run"), this.settings("tests"));
        await this.state.update(settingsKeys.run, migrated.run);
        await this.state.update(settingsKeys.tests, migrated.tests);
        await this.state.update(oldSettingsKey, undefined);
    }
    dispose() {
        this.tasks.forEach((task) => {
            task.stopping = true;
            task.execution?.terminate();
        });
        this.disposables.forEach((disposable) => disposable.dispose());
    }
    /**
     * Starts the tasks the workspace remembers as on, each switch's of each script and package, once, when there is a
     * compiler to run: the extension calls it each time it has found one. A live tests task that runs a file's tests
     * alone, from a compiler that can't tell what a change reaches, starts at the next save instead.
     */
    restore() {
        if (this.restored || !this.compiler()) {
            return;
        }
        this.restored = true;
        void this.migrate().then(async () => {
            const impacted = await this.runsImpacted();
            for (const which of ["run", "tests"]) {
                for (const [key, on] of Object.entries(this.settings(which))) {
                    if (!on || !fs.existsSync(key)) {
                        continue;
                    }
                    const target = (0, live_1.targetOf)(key, fs.statSync(key).isDirectory() ? key : undefined);
                    if (which === "run") {
                        void this.startRun(target, false);
                    }
                    else if (impacted) {
                        void this.startLiveTests(target, target.target, false);
                    }
                }
            }
        });
    }
    /** The script or package of the active editor's file, if it is a Nanyx file on disk. */
    activeTarget() {
        const document = vscode.window.activeTextEditor?.document;
        if (!document || document.languageId !== "nanyx" || document.uri.scheme !== "file") {
            return undefined;
        }
        return { target: (0, live_1.targetOf)(document.fileName, (0, live_1.packageDirectoryOf)(document.fileName)), document };
    }
    /** Each script's and package's setting of the switch `which`, as the workspace remembers them. */
    settings(which) {
        return this.state.get(settingsKeys[which], {});
    }
    /** Whether the switch `which` is on for `target`. */
    setting(target, which) {
        return this.settings(which)[target.key];
    }
    /** Turns the switch `which` on or off for `target`, as the workspace remembers it. */
    async setSetting(target, which, on) {
        const settings = { ...this.settings(which) };
        if (on) {
            settings[target.key] = true;
        }
        else {
            delete settings[target.key];
        }
        await this.state.update(settingsKeys[which], settings);
    }
    /** Asks the language server what the active file's entry point is, and shows it. */
    async refresh() {
        await this.runsImpacted();
        const active = this.activeTarget();
        if (active) {
            const info = await this.infoOf(active.document);
            // A package's entry point is known from a file that marks one: another of its files has none of its own.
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
        // Each switch's row, with its own start or stop button (see the view's menus in package.json).
        const switchRow = /^Live (run is|tests are) (on|off)$/.exec(row.label);
        if (switchRow) {
            const on = switchRow[2] === "on";
            item.contextValue = `${switchRow[1] === "run is" ? "liveRun" : "liveTests"}${on ? "On" : "Off"}`;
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
            return [{ label: "Open a .nyx file", tooltip: "Live mode re-runs a script, or a package's program, on every save." }];
        }
        const info = this.infos.get(active.target.key);
        const tests = this.testsOf(active.document.fileName);
        return (0, live_1.rowsOf)(active.target, info, (0, live_1.isOn)(info, this.setting(active.target, "run")), tests, (0, live_1.testsOn)(tests, this.setting(active.target, "tests")), this.show());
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
    /**
     * Sets the context key the Live mode view's Start and Stop buttons read: whether either switch of live mode is on for
     * the active file.
     */
    async updateContext() {
        const active = this.activeTarget();
        const on = active !== undefined && (this.setting(active.target, "run") === true || this.setting(active.target, "tests") === true);
        await vscode.commands.executeCommand("setContext", contextOn, on);
    }
    /**
     * Starts live mode for the active file's script or package, both switches: its run, if it has an entry point, and its
     * tests, if it has tests, each brought to the front if it is running already.
     */
    async start() {
        const found = await this.activeForStart();
        if (!found) {
            return;
        }
        const { active, hasEntry, anyTests } = found;
        if (!hasEntry && !anyTests) {
            void vscode.window.showInformationMessage(`${active.target.name} has no entry point or tests to run.`);
            return;
        }
        if (hasEntry) {
            await this.setSetting(active.target, "run", true);
            this.changed.fire();
            await this.startRun(active.target, true);
        }
        if (anyTests) {
            await this.startLiveTests(active.target, active.document.fileName, !hasEntry);
        }
    }
    /** The active file's script or package, listed afresh, and whether it has an entry point and tests to run. */
    async activeForStart() {
        const active = this.activeTarget();
        if (!active) {
            void vscode.window.showInformationMessage("Live mode is for a .nyx file: open one first.");
            return undefined;
        }
        await Promise.all([this.refresh(), this.tests.relist(active.document.fileName)]);
        const info = this.infos.get(active.target.key);
        const hasEntry = info !== undefined && info.entry !== null;
        const anyTests = this.hasTests(active.target, active.document.fileName, await this.runsImpacted());
        return { active, hasEntry, anyTests };
    }
    /**
     * Starts one switch of live mode, `which`, for the active file's script or package, whatever else the file has: its
     * live run, or its live tests, brought to the front.
     */
    async startSwitch(which) {
        const found = await this.activeForStart();
        if (!found) {
            return;
        }
        const { active, hasEntry, anyTests } = found;
        if (which === "run" ? !hasEntry : !anyTests) {
            void vscode.window.showInformationMessage(`${active.target.name} has no ${which === "run" ? "entry point" : "tests"} to run.`);
            return;
        }
        if (which === "run") {
            await this.setSetting(active.target, "run", true);
            this.changed.fire();
            await this.startRun(active.target, true);
        }
        else {
            await this.startLiveTests(active.target, active.document.fileName, true);
        }
    }
    /**
     * Turns live tests on for `target`, from `file`, their task's terminal brought to the front if `reveal`. Where their
     * task runs what a change reaches, it turns the Testing view's eye button on for them, through VS Code's own command,
     * so that the eye shows that live tests are on: VS Code then starts a continuous run, which turns live tests on (see
     * `runContinuously`). Where it can't, as when VS Code has no such command or doesn't start the run within a few
     * seconds, or the task runs a file's tests alone, it turns live tests on itself, and the eye stays off.
     */
    async startLiveTests(target, file, reveal) {
        const subject = target.target;
        if ((await this.runsImpacted()) && !this.continuous.has(subject) && (await this.tests.turnOnContinuousRun(subject))) {
            const task = await this.taskStarting(testsKey(subject), 5000);
            if (task) {
                if (reveal) {
                    this.reveal(task);
                }
                return;
            }
        }
        await this.setSetting(target, "tests", true);
        this.changed.fire();
        await this.startTests(target, file, reveal);
    }
    /** The live task kept by `key`, once it is there, waiting up to `within` milliseconds for it: none if it isn't by then. */
    async taskStarting(key, within) {
        for (let waited = 0; waited <= within; waited += 50) {
            const task = this.tasks.get(key);
            if (task) {
                return task;
            }
            await new Promise((resolve) => setTimeout(resolve, 50));
        }
        return undefined;
    }
    /** Stops one switch of live mode, `which`, for the active file's script or package: its live run, or its live tests. */
    async stopSwitch(which) {
        const active = this.activeTarget();
        if (active) {
            await this.turnOff(active.target, which);
        }
    }
    /**
     * Turns the switch `which` off for `target`, and stops its tasks: its run's, or each of its tests' with the
     * continuous run of the Testing view that one serves, which is the same switch.
     */
    async turnOff(target, which) {
        await this.setSetting(target, which, false);
        const tasks = [...this.tasks.values()].filter((task) => task.target.key === target.key && task.which === which);
        await Promise.all(tasks.map((task) => this.stopTask(task)));
        if (which === "tests") {
            // The eye button goes off with them, through VS Code's own command where there is one, and the continuous run ends.
            const continuous = this.continuous.get(target.target);
            if (continuous) {
                await this.tests.turnOffContinuousRun(target.target);
                continuous.end();
            }
        }
        else {
            this.entered.clear("live");
        }
        this.changed.fire();
    }
    /** Stops live mode for every script and package it is on for, both switches, and every live task. */
    async stop() {
        const wasOn = new Set([...Object.entries(this.settings("run")), ...Object.entries(this.settings("tests"))].filter(([, on]) => on).map(([key]) => key)).size;
        const running = this.tasks.size;
        await this.state.update(settingsKeys.run, {});
        await this.state.update(settingsKeys.tests, {});
        await Promise.all([...this.tasks.values()].map((task) => this.stopTask(task)));
        // Each eye button that is on goes off, and its continuous run ends.
        await Promise.all([...this.continuous.keys()].map((subject) => this.tests.turnOffContinuousRun(subject)));
        [...this.continuous.values()].forEach((continuous) => continuous.end());
        this.entered.clear("live");
        this.changed.fire();
        const stopped = running > 0 ? `, and ${running} task${running === 1 ? "" : "s"} stopped` : "";
        void vscode.window.showInformationMessage(wasOn + running === 0 ? "Live mode wasn't on anywhere." : `Live mode is off for ${wasOn === 1 ? "the 1 script or package" : `all ${wasOn} scripts and packages`} it was on for${stopped}.`);
    }
    /** Brings the terminal of the active file's live task, its run's or its tests', to the front. */
    showTerminal() {
        const active = this.activeTarget();
        const task = active &&
            (this.tasks.get(active.target.key) ?? this.tasks.get(testsKey(active.document.fileName)) ?? this.tasks.get(testsKey(active.target.target)));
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
    /**
     * The tests live mode runs for `file`, as the Testing view last listed them, and how its last live run of them went:
     * the whole script's or package's, when its task runs what a change reaches, as it did when last asked, or else the
     * file's own.
     */
    testsOf(file) {
        const target = (0, live_1.targetOf)(file, (0, live_1.packageDirectoryOf)(file));
        return this.impactedKnown
            ? { ...this.tests.testsOfRoot(target.target), last: this.lastTests.get(target.target), wholeTarget: true }
            : { ...this.tests.testsOf(file), last: this.lastTests.get(file) };
    }
    /**
     * Whether live mode's task for tests runs what a change reaches, of the whole script or package, as a compiler with
     * `nanyx test --impacted` can while runs record coverage (`nanyx.testing.coverage`), or else only the saved file's
     * own tests.
     */
    async runsImpacted() {
        const executable = this.compiler();
        this.impactedKnown = executable !== undefined && (await this.tests.runsImpacted(executable));
        return this.impactedKnown;
    }
    /** Whether live mode has tests to run for `file` of `target`: the file's own, or, with `impacted`, the whole target's. */
    hasTests(target, file, impacted) {
        return (impacted ? this.tests.testsOfRoot(target.target) : this.tests.testsOf(file)).count > 0;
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
        if ((0, live_1.isOn)(this.infos.get(target.key), this.setting(target, "run")) && !this.tasks.has(target.key)) {
            await this.startRun(target, false);
        }
        // The tests a change reaches, of the whole script or package, which its task's watch finds itself; with an older
        // compiler, the file's own tests alone.
        const impacted = await this.runsImpacted();
        const subject = (0, live_1.testsSubjectOf)(target, document.fileName, impacted);
        if (this.setting(target, "tests") === true && this.hasTests(target, document.fileName, impacted) && !this.tasks.has(testsKey(subject))) {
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
            ended: runEnded,
            // A browser app's page is served, and the Timeline view reaches its timeline there.
            stderrLine: (line) => {
                const address = (0, timelineClient_1.servedAddress)(line);
                if (address !== undefined)
                    this.servedAt(address, target.directory);
            }
        });
        const live = {
            name,
            target,
            which: "run",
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
    async startTests(target, file, reveal) {
        // Asked first, so that nothing waits between seeing no task running and starting one. A compiler that records
        // coverage runs what a change reaches, of the whole script or package.
        const impacted = await this.runsImpacted();
        await this.startTestsTask(target, (0, live_1.testsSubjectOf)(target, file, impacted), impacted, impacted, reveal);
    }
    /**
     * Starts live mode's task for the tests of `subject`, of `target`: the whole script or package when `wholeTarget`, or
     * else a file, running what a change reaches when `impacted`. A task running already for them is kept, brought to the
     * front if `reveal`. Each run is a run of the Testing view of its own: of what the continuous run on includes, if
     * there is one, or else of the tests.
     */
    async startTestsTask(target, subject, wholeTarget, impacted, reveal) {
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
        const limit = vscode.workspace.getConfiguration("nanyx").get("live.timeLimit", 10);
        const watch = this.tests.liveWatch(subject, wholeTarget, () => this.continuous.get(subject));
        const name = (0, live_1.taskName)(target, subject);
        const directory = wholeTarget ? target.directory : path.dirname(subject);
        const task = (0, liveTask_1.watchTask)(name, testsKey(subject), executable, (0, live_1.liveTestArguments)(subject, limit, impacted, impacted), directory, {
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
                return (0, tests_1.liveTestLine)(line);
            }
        });
        await this.execute(testsKey(subject), { name, target, which: "tests", stopping: false, ended: () => void watch.ended() }, task, reveal);
    }
    /**
     * Serves a continuous run of the Testing view, `continuous`, of the tests of `root`, a script or a package's
     * directory: the eye button is live tests' switch, so turning it on turns live tests on, starting their task, which
     * runs once and then on each save, or keeping the one running. It runs what a change reaches, or, with a compiler
     * that can't tell, every test. Turning the eye off, `token`'s cancellation, turns live tests off; turning live tests
     * off another way ends the continuous run.
     */
    async runContinuously(root, continuous, token) {
        const target = (0, live_1.targetOf)(root, fs.existsSync(root) && fs.statSync(root).isDirectory() ? root : undefined);
        const subject = target.target;
        let end = () => { };
        const ended = new Promise((resolve) => {
            end = () => resolve("ended");
            const cancelled = token.onCancellationRequested(() => {
                cancelled.dispose();
                resolve("cancelled");
            });
            if (token.isCancellationRequested) {
                resolve("cancelled");
            }
        });
        const serving = { ...continuous, end };
        this.continuous.get(subject)?.end();
        this.continuous.set(subject, serving);
        await this.setSetting(target, "tests", true);
        this.changed.fire();
        await this.startTestsTask(target, subject, true, await this.runsImpacted(), false);
        const how = await ended;
        if (this.continuous.get(subject) === serving) {
            this.continuous.delete(subject);
        }
        if (how === "cancelled") {
            await this.turnOff(target, "tests");
        }
        this.changed.fire();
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
     * After a task has ended: if it is a live task, forgets it, and, unless live mode stopped it itself, turns its own
     * switch off for its script or package, its live run's or its live tests', and says so.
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
            void this.turnOff(task.target, task.which);
            void vscode.window.showInformationMessage(`Live ${task.which === "run" ? "run" : "tests"} off for ${task.target.name}: ${task.name} was stopped.`);
        }
        this.changed.fire();
    }
}
exports.LiveMode = LiveMode;
//# sourceMappingURL=liveMode.js.map