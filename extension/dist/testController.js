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
exports.TestExplorer = exports.COMMAND_DEBUG_TEST = exports.COMMAND_RUN_TEST = void 0;
const child_process_1 = require("child_process");
const crypto_1 = require("crypto");
const fs = __importStar(require("fs"));
const os = __importStar(require("os"));
const path = __importStar(require("path"));
const vscode = __importStar(require("vscode"));
const dbgValues_1 = require("./dbgValues");
const debugger_1 = require("./debugger");
const tests_1 = require("./tests");
/** How many packages the language server is asked to list at once: each is a check, so more would hold up its other answers. */
const listingsAtOnce = 2;
/** The command a "Run test" link runs, with the test item's ID. */
exports.COMMAND_RUN_TEST = "nanyx.runTest";
/** The command a "Debug test" link runs, with the test item's ID. */
exports.COMMAND_DEBUG_TEST = "nanyx.debugTest";
/** How long a debug run waits for `nanyx test --debug` to say which port it listens on: long enough for a first build. */
const listenWithin = 120000;
/** The text of `file`, or `fallback` when it can't be read. */
function readOr(file, fallback) {
    try {
        return fs.readFileSync(file, "utf8");
    }
    catch {
        return fallback;
    }
}
/**
 * The test explorer: the tests of each package in the workspace, and of each script open outside one, as
 * `nanyx test --list --format json` lists them, refreshed when a `.nyx` or `.nyxp` file is saved, created or deleted;
 * runs of a test, a module's tests or a package's, through `nanyx test --format json`; and a "Run test" link above
 * each test (see `tests.ts` for the model, which is tested apart from VS Code).
 */
class TestExplorer {
    constructor(compiler, client, log, dbg) {
        this.compiler = compiler;
        this.client = client;
        this.log = log;
        this.dbg = dbg;
        this.controller = vscode.tests.createTestController("nanyx", "Nanyx");
        this.roots = new Map();
        this.ioTag = new vscode.TestTag("io");
        this.crashesTag = new vscode.TestTag("crashes");
        this.lensesChanged = new vscode.EventEmitter();
        this.onDidChangeCodeLenses = this.lensesChanged.event;
        this.disposables = [];
        /** The files changed since the last listing, and whether everything is to be listed again. */
        this.changed = new Set();
        this.everything = false;
        /** The last listing of each package and script, by what `nanyx test` is given. */
        this.listings = new Map();
        /** The refresh running last, and what cancels its listings, which a newer one does. */
        this.generation = 0;
        this.controller.resolveHandler = async (item) => {
            if (!item) {
                await this.refresh();
            }
        };
        this.controller.refreshHandler = () => this.refresh();
        this.controller.createRunProfile("Run", vscode.TestRunProfileKind.Run, async (request, token) => {
            await this.run(request, token);
        }, true);
        this.controller.createRunProfile("Debug", vscode.TestRunProfileKind.Debug, async (request, token) => {
            await this.run(request, token, false, true);
        }, true);
        const watcher = vscode.workspace.createFileSystemWatcher("**/*.{nyx,nyxp}");
        const later = (uri) => this.refreshLater(uri.fsPath);
        this.disposables.push(this.controller, this.lensesChanged, watcher, watcher.onDidChange(later), watcher.onDidCreate(later), watcher.onDidDelete(later), vscode.workspace.onDidOpenTextDocument((document) => document.languageId === "nanyx" && document.uri.scheme === "file" && later(document.uri)), vscode.languages.registerCodeLensProvider({ language: "nanyx" }, this), vscode.commands.registerCommand(exports.COMMAND_RUN_TEST, (id) => this.runOne(id)), vscode.commands.registerCommand(exports.COMMAND_DEBUG_TEST, (id) => this.runOne(id, true)));
    }
    dispose() {
        clearTimeout(this.refreshTimer);
        this.disposables.forEach((disposable) => disposable.dispose());
    }
    /**
     * Lists again, a moment after a file changes, the tests of the package or script it is in, once for several changes
     * together; with no file, every package's and script's.
     */
    refreshLater(file) {
        if (file === undefined) {
            this.everything = true;
        }
        else if ((0, tests_1.isListed)(file, (vscode.workspace.workspaceFolders ?? []).map((folder) => folder.uri.fsPath))) {
            this.changed.add(file);
        }
        else {
            // A file in a directory whose packages aren't listed, as another worktree's, changes nothing listed.
            return;
        }
        clearTimeout(this.refreshTimer);
        this.refreshTimer = setTimeout(() => void this.refresh(false), 1000);
    }
    /** Lists again now the tests of the package or script `file` is in, and of any not listed yet, as a save in live mode does. */
    relist(file) {
        this.changed.add(file);
        return this.refresh(false);
    }
    /**
     * Lists the tests of each package in the workspace, and of each script open outside one: every one's when `all` is
     * set, as the view's refresh button asks, or else those of the packages and scripts files have changed in since, and
     * of any not listed yet. At most `listingsAtOnce` run at once, and a refresh stops those of the one before.
     */
    async refresh(all = true) {
        // A listing asked for later is this one.
        clearTimeout(this.refreshTimer);
        const everything = all || this.everything;
        const changed = [...this.changed];
        this.everything = false;
        this.changed.clear();
        const client = this.client();
        if (!client) {
            return;
        }
        const generation = ++this.generation;
        this.listingsCancelled?.cancel();
        this.listingsCancelled?.dispose();
        const cancelled = new vscode.CancellationTokenSource();
        this.listingsCancelled = cancelled;
        // Without an exclude of its own, `findFiles` leaves out what `files.exclude` does.
        const manifests = await vscode.workspace.findFiles("**/*.nyxp");
        const folders = (vscode.workspace.workspaceFolders ?? []).map((folder) => folder.uri.fsPath);
        const directories = manifests.map((manifest) => manifest.fsPath).filter((manifest) => (0, tests_1.isListed)(manifest, folders)).map((manifest) => path.dirname(manifest));
        const scripts = vscode.workspace.textDocuments
            .filter((document) => document.languageId === "nanyx" && document.uri.scheme === "file" && document.fileName.endsWith(".nyx"))
            .map((document) => document.fileName)
            .filter((file) => !directories.some((directory) => file.startsWith(directory + path.sep)));
        const targets = [
            ...directories.map((directory) => ({ target: directory, directory })),
            ...scripts.map((script) => ({ target: script, directory: path.dirname(script) }))
        ];
        const names = targets.map(({ target }) => target);
        const owners = new Set(changed.map((file) => (0, tests_1.ownerOf)(file, names)));
        const stale = targets.filter(({ target }) => everything || owners.has(target) || !this.listings.has(target));
        const found = await (0, tests_1.mapLimited)(stale, listingsAtOnce, async (target) => generation === this.generation ? { ...target, listing: await this.list(client, target.target, cancelled.token) } : undefined);
        // A newer refresh has stopped this one's listings, and shows its own.
        if (generation !== this.generation) {
            return;
        }
        found.forEach((each) => each && this.listings.set(each.target, each));
        [...this.listings.keys()].filter((target) => !names.includes(target)).forEach((target) => this.listings.delete(target));
        this.roots.clear();
        const items = [];
        for (const { target, directory, listing } of this.listings.values()) {
            if (listing.failure) {
                items.push(this.failedItem(target, listing.failure));
                continue;
            }
            if (listing.tests.length === 0) {
                continue;
            }
            const root = { target, directory, modules: (0, tests_1.modulesOf)(listing.tests) };
            this.roots.set((0, tests_1.rootId)(target), root);
            items.push(this.rootItem(root));
        }
        this.controller.items.replace(items);
        this.lensesChanged.fire();
    }
    /**
     * The listing of `target`'s tests, as the language server's `nanyx/tests` gives it from a check in its own process,
     * which reuses the modules it has checked already: none when it can't list them, which it logs, and for a package
     * whose manifest it can't read, why.
     */
    async list(client, target, token) {
        try {
            const listed = await client.sendRequest("nanyx/tests", { target }, token);
            if (listed.error) {
                this.log(`Listing the tests of ${target}: ${listed.error}`);
            }
            const failure = listed.error
                ? { error: listed.error, manifest: listed.manifest ?? undefined, errors: listed.errors ?? [] }
                : undefined;
            return { built: listed.built, tests: listed.tests, failure };
        }
        catch (error) {
            if (!token.isCancellationRequested) {
                this.log(`Listing the tests of ${target}: ${error instanceof Error ? error.message : String(error)}`);
            }
            return { built: false, tests: [] };
        }
    }
    /**
     * The tree of `root`: the package or script, each module, and each test, where it is written. Each row of a test
     * marked `@test(#cases(rows))` is a child of its test, labelled with its number, `[2]`, with its values as its
     * description, so that it can be run or debugged alone, and its test runs every row.
     */
    rootItem(root) {
        const item = this.controller.createTestItem((0, tests_1.rootId)(root.target), path.basename(root.target), vscode.Uri.file(root.target));
        for (const module of root.modules) {
            const moduleItem = this.controller.createTestItem((0, tests_1.moduleId)(root.target, module.module), module.module);
            for (const test of module.tests) {
                const at = (0, tests_1.positionOf)(root.directory, test.file, test.line, test.column);
                const testItem = (id, label) => {
                    const created = this.controller.createTestItem(id, label, vscode.Uri.file(at.path));
                    created.range = new vscode.Range(at.line, at.character, at.line, at.character);
                    created.tags = [...(test.io ? [this.ioTag] : []), ...(test.crashes ? [this.crashesTag] : [])];
                    return created;
                };
                if (test.row === undefined) {
                    moduleItem.children.add(testItem((0, tests_1.testId)(root.target, test.name), test.test));
                    continue;
                }
                const ofCase = (0, tests_1.testId)(root.target, (0, tests_1.caseTestOf)(test));
                const caseItem = moduleItem.children.get(ofCase) ?? testItem(ofCase, test.test);
                moduleItem.children.add(caseItem);
                const rowItem = testItem((0, tests_1.testId)(root.target, test.name), (0, tests_1.rowLabel)(test.row));
                rowItem.description = test.values;
                caseItem.children.add(rowItem);
            }
            item.children.add(moduleItem);
        }
        return item;
    }
    /**
     * The item of the package `target`, whose tests couldn't be listed for `failure`: marked errored, with its first error
     * as its description and every error in its message, and opening the manifest at the first error when clicked.
     */
    failedItem(target, failure) {
        const shown = (0, tests_1.failureShownAs)(failure);
        const item = this.controller.createTestItem((0, tests_1.rootId)(target), path.basename(target), shown.place && vscode.Uri.file(shown.place.path));
        if (shown.place) {
            item.range = new vscode.Range(shown.place.line, shown.place.character, shown.place.line, shown.place.character);
        }
        item.description = shown.description;
        item.error = shown.message;
        return item;
    }
    /** A "Run test" link and a "Debug test" link above each test of `document`. */
    provideCodeLenses(document) {
        const lenses = [];
        this.controller.items.forEach((root) => root.children.forEach((module) => module.children.forEach((test) => {
            if (test.uri?.fsPath === document.uri.fsPath && test.range) {
                lenses.push(new vscode.CodeLens(test.range, { title: "Run test", command: exports.COMMAND_RUN_TEST, arguments: [test.id] }), new vscode.CodeLens(test.range, { title: "Debug test", command: exports.COMMAND_DEBUG_TEST, arguments: [test.id] }));
            }
        })));
        return lenses;
    }
    /** Runs the test whose item has the ID `id`, as its "Run test" link does, or debugs it, as its "Debug test" link does. */
    async runOne(id, debug = false) {
        let found;
        this.controller.items.forEach((root) => root.children.forEach((module) => (found ?? (found = module.children.get(id)))));
        if (found) {
            const cancel = new vscode.CancellationTokenSource();
            await this.run(new vscode.TestRunRequest([found]), cancel.token, false, debug);
            cancel.dispose();
        }
    }
    /**
     * Debugs the tests written in `file`, a full path, as **Nanyx: Debug the current file** does for a test file: one
     * with tests, as last listed, and no `@entry`, which is a program, debugged as one. Gives whether it is such a file.
     */
    debugFile(file) {
        const found = this.testsIn(file);
        const text = vscode.workspace.textDocuments.find((document) => document.fileName === file)?.getText() ?? readOr(file, "");
        if (!found || (0, tests_1.hasEntry)(text)) {
            return false;
        }
        const items = found.names.map((name) => this.itemOf(found.root, name)).filter((item) => item !== undefined);
        const cancel = new vscode.CancellationTokenSource();
        void this.run(new vscode.TestRunRequest(items), cancel.token, false, true).finally(() => cancel.dispose());
        return true;
    }
    /**
     * Runs what `request` chooses, a run of `nanyx test` for each package or script it chooses from, under the debugger
     * when `debug` is set, and gives how many of its tests passed and how many didn't.
     */
    async run(request, token, filesInMemory = false, debug = false) {
        const executable = this.compiler();
        const run = this.controller.createTestRun(request);
        const counts = { passed: 0, failed: 0 };
        try {
            if (!executable) {
                run.appendOutput("The Nanyx compiler isn't available.\r\n");
                return counts;
            }
            for (const [id, chosen] of this.chosenByRoot(request)) {
                if (token.isCancellationRequested) {
                    break;
                }
                const root = this.roots.get(id);
                if (root) {
                    await this.runRoot(executable, run, root, chosen, token, counts, filesInMemory, debug);
                }
            }
        }
        finally {
            run.end();
        }
        return counts;
    }
    /** The tests written in `file`, a full path, with the root they are listed under. */
    testsIn(file) {
        for (const root of this.roots.values()) {
            const tests = root.modules
                .flatMap((module) => module.tests)
                .filter((test) => (0, tests_1.positionOf)(root.directory, test.file, test.line).path === file);
            if (tests.length > 0) {
                return { root, names: tests.map((test) => test.name), io: tests.filter((test) => test.io).length };
            }
        }
        return undefined;
    }
    /** How many tests are written in `file`, a full path, and how many of them are `@test(#io)`, as last listed. */
    testsOf(file) {
        const found = this.testsIn(file);
        return { count: found?.names.length ?? 0, io: found?.io ?? 0 };
    }
    /** The items `request` chooses, by the root they are in: every root when it chooses none. */
    chosenByRoot(request) {
        const chosen = new Map();
        const all = [];
        this.controller.items.forEach((root) => all.push(root));
        for (const item of request.include ?? all) {
            let top = item;
            while (top.parent) {
                top = top.parent;
            }
            chosen.set(top.id, [...(chosen.get(top.id) ?? []), item]);
        }
        return chosen;
    }
    /**
     * Runs the items `chosen` of `root` in `run`, each test's result shown as its object arrives. With `debug`, they run
     * under the debugger, `nanyx test --debug`, which a debug session connects to once it listens; one that ends before
     * then says why in a notification.
     */
    async runRoot(executable, run, root, chosen, token, counts, filesInMemory, debug) {
        const rootChosen = chosen.some((item) => item.id === (0, tests_1.rootId)(root.target));
        const chosenModules = root.modules.filter((module) => chosen.some((item) => item.id === (0, tests_1.moduleId)(root.target, module.module))).map((module) => module.module);
        const chosenTests = (0, tests_1.chosenNames)(root.modules.flatMap((module) => module.tests), (name) => chosen.some((item) => item.id === (0, tests_1.testId)(root.target, name)));
        const selection = (0, tests_1.selectionOf)(rootChosen, root.modules, chosenModules, chosenTests);
        const tests = root.modules
            .flatMap((module) => module.tests)
            .filter((test) => selection.kind === "all" || (selection.kind === "module" ? test.module === selection.module : selection.names.includes(test.name)));
        const items = new Map(tests.map((test) => [test.name, this.itemOf(root, test.name)]));
        items.forEach((item) => item && run.enqueued(item));
        // The values of the tests' dbgs replace those of the run before, in each file they reach.
        const state = { run, root, items, counts, dbgRun: this.dbg.beginRun(), diagnostics: [], ended: new Set() };
        const portFile = path.join(os.tmpdir(), `nanyx-debug-${(0, crypto_1.randomUUID)()}.port`);
        const process = (0, child_process_1.spawn)(executable, debug ? (0, tests_1.debugRunArguments)(root.target, selection, portFile) : (0, tests_1.runArguments)(root.target, selection, filesInMemory), {
            cwd: root.directory
        });
        const cancelled = token.onCancellationRequested(() => process.kill());
        const splitter = new tests_1.LineSplitter();
        const take = (line) => this.take(state, line);
        process.stdout.setEncoding("utf8");
        process.stdout.on("data", (chunk) => splitter.push(chunk).forEach(take));
        let errors = "";
        process.stderr.setEncoding("utf8");
        process.stderr.on("data", (chunk) => (errors += chunk));
        process.on("error", (error) => (errors += error.message));
        let closed = false;
        const exited = new Promise((resolve) => {
            process.on("close", () => resolve());
            process.on("error", () => resolve());
        }).then(() => {
            closed = true;
        });
        let refused;
        let listened = false;
        if (debug) {
            const written = await (0, debugger_1.portWritten)(portFile, listenWithin, () => closed);
            fs.rmSync(portFile, { force: true });
            if (written && "port" in written) {
                listened = true;
                const started = await vscode.debug.startDebugging(vscode.workspace.getWorkspaceFolder(vscode.Uri.file(root.directory)), {
                    type: "nanyx",
                    request: "launch",
                    name: `Debug ${chosen.length === 1 ? this.labelOf(root, chosen[0]) : path.basename(root.target)}`,
                    program: root.target,
                    port: written.port
                });
                if (!started) {
                    process.kill();
                }
            }
            else {
                refused = written && "refused" in written ? written.refused : undefined;
                if (!closed) {
                    process.kill();
                }
            }
        }
        await exited;
        splitter.end().forEach(take);
        cancelled.dispose();
        // A debug run that ended before its debugger listened says why, as its build's first error, beside the items it marks.
        if (debug && !listened && !token.isCancellationRequested) {
            const why = (0, tests_1.debugFailure)(state.diagnostics, refused, errors);
            void vscode.window
                .showErrorMessage(`Nanyx: the tests couldn't be debugged: ${why}`, "Show Output")
                .then((choice) => choice && vscode.commands.executeCommand("testing.showMostRecentOutput"));
        }
        if (errors.trim() !== "") {
            run.appendOutput(errors.replace(/\r?\n/g, "\r\n"));
        }
        // A test the run didn't report, as when it was cancelled or `nanyx test` couldn't start, is skipped.
        items.forEach((item, name) => item && !state.ended.has(name) && run.skipped(item));
    }
    /** Shows what the line `line` of `nanyx test --format json` says in the run `state`. */
    take(state, line) {
        const { run, root, items, counts } = state;
        const event = (0, tests_1.parseLine)(line);
        switch (event?.type) {
            case "diagnostic":
                state.diagnostics.push(event);
                break;
            case "start":
                run.appendOutput(`Running ${event.tests} tests in ${event.name}${event.deferredErrors > 0 ? ` with ${event.deferredErrors} deferred errors` : ""}, with seed ${event.seed}\r\n`);
                items.forEach((item) => item && run.started(item));
                break;
            case "test":
                state.ended.add(event.name);
                this.show(run, root, items.get(event.name), event);
                if (event.outcome === "passed") {
                    counts.passed++;
                }
                else {
                    counts.failed++;
                }
                if (event.dbg && event.dbg.length > 0) {
                    this.dbg.add(state.dbgRun, (0, dbgValues_1.testHits)(root.directory, event.dbg));
                }
                break;
            case "summary":
                if (!event.built) {
                    const message = new vscode.TestMessage((0, tests_1.buildFailureMessage)(state.diagnostics));
                    items.forEach((item) => item && run.errored(item, message));
                }
                break;
        }
    }
    /**
     * What live mode's task for the tests written in `file`, a full path, tells of each run of its watch, `nanyx test
     * --watch --format json`: each is a run of the Testing view of the file's tests, as last listed when it starts, their
     * `dbg` values shown in the editor, and a test it didn't report, as one a run stopped before, is skipped.
     */
    liveWatch(file) {
        let current;
        const finish = () => {
            if (!current) {
                return undefined;
            }
            const { run, items, ended, counts } = current;
            items.forEach((item, name) => item && !ended.has(name) && run.skipped(item));
            run.end();
            current = undefined;
            return counts;
        };
        return {
            started: () => {
                finish();
                const found = this.testsIn(file);
                if (!found) {
                    return;
                }
                const items = new Map(found.names.map((name) => [name, this.itemOf(found.root, name)]));
                const request = new vscode.TestRunRequest([...items.values()].filter((item) => item !== undefined));
                const run = this.controller.createTestRun(request, `Live: ${path.basename(file)}`, false);
                items.forEach((item) => item && run.enqueued(item));
                current = { run, root: found.root, items, counts: { passed: 0, failed: 0 }, dbgRun: this.dbg.beginRun(), diagnostics: [], ended: new Set() };
            },
            line: (line) => current && this.take(current, line),
            ended: finish
        };
    }
    /** What `item` of `root` is called in a debug session's name: a row with its test's label, `doubles each [2]`. */
    labelOf(root, item) {
        return item.parent && item.parent.id.startsWith((0, tests_1.testId)(root.target, "")) ? `${item.parent.label} ${item.label}` : item.label;
    }
    /** The item of the test of the full name `name` in `root`: a module's child, or a row's, its test's child. */
    itemOf(root, name) {
        const id = (0, tests_1.testId)(root.target, name);
        let found;
        this.controller.items.get((0, tests_1.rootId)(root.target))?.children.forEach((module) => {
            found ?? (found = module.children.get(id));
            module.children.forEach((test) => (found ?? (found = test.children.get(id))));
        });
        return found;
    }
    /** Shows how the test `event` ended, on its item: its state, and for a failure its message, place and stack. */
    show(run, root, item, event) {
        if (!item) {
            return;
        }
        const result = (0, tests_1.resultOf)(event);
        if (result.output !== "") {
            run.appendOutput(result.output.trimEnd().replace(/\r?\n/g, "\r\n") + "\r\n", undefined, item);
        }
        if (result.state === "passed") {
            run.passed(item);
            return;
        }
        const message = new vscode.TestMessage(result.message ?? "It failed");
        const place = result.place ? (0, tests_1.positionOf)(root.directory, result.place.file, result.place.line, result.place.column) : undefined;
        if (place) {
            message.location = new vscode.Location(vscode.Uri.file(place.path), new vscode.Position(place.line, place.character));
        }
        else if (item.uri && item.range) {
            message.location = new vscode.Location(item.uri, item.range);
        }
        message.stackTrace = result.stack.map((frame) => {
            if (frame.file && frame.line) {
                const at = (0, tests_1.positionOf)(root.directory, frame.file, frame.line);
                return new vscode.TestMessageStackFrame(frame.function, vscode.Uri.file(at.path), new vscode.Position(at.line, 0));
            }
            return new vscode.TestMessageStackFrame(frame.function, undefined, undefined);
        });
        run.failed(item, message);
    }
}
exports.TestExplorer = TestExplorer;
//# sourceMappingURL=testController.js.map