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
const process_1 = require("process");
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
 * Whether `a` and `b` are the same file's path, as VS Code reads paths: on Windows, a drive letter written in either
 * case, as the compiler and the editor may write it, is the same drive.
 */
function samePath(a, b) {
    return vscode.Uri.file(a).fsPath === vscode.Uri.file(b).fsPath;
}
/** Whether the user wants test runs to record coverage (`nanyx.testing.coverage`). */
function coverageWanted() {
    return vscode.workspace.getConfiguration("nanyx").get("testing.coverage", true);
}
/** `range`, a coverage point's, as VS Code's. */
function rangeOf(range) {
    return new vscode.Range(range.startLine, range.startCharacter, range.endLine, range.endCharacter);
}
/** A file's coverage in VS Code's coverage view, which knows the file it is of, to give its statements when asked. */
class NanyxFileCoverage extends vscode.FileCoverage {
    constructor(file, covered, total, includesTests) {
        super(vscode.Uri.file(file), new vscode.TestCoverageCount(covered, total), undefined, undefined, includesTests);
        this.file = file;
    }
}
/**
 * VS Code's own commands that turn a continuous run on and off for test items, as the eye button does, which an
 * extension can call though they aren't part of its API (see `TestExplorer.turnOnContinuousRun`).
 */
const startContinuousRun = "testing.startContinuousRunFromExtension";
const stopContinuousRun = "testing.stopContinuousRunFromExtension";
/**
 * The test explorer: the tests of each package in the workspace, and of each script open outside one, as
 * `nanyx test --list --format json` lists them, refreshed when a `.nyx` or `.nyxp` file is saved, created or deleted;
 * runs of a test, a module's tests or a package's, through `nanyx test --format json`; and a "Run test" link above
 * each test (see `tests.ts` for the model, which is tested apart from VS Code).
 */
class TestExplorer {
    constructor(compiler, client, log, dbg, coverage) {
        this.compiler = compiler;
        this.client = client;
        this.log = log;
        this.dbg = dbg;
        this.coverage = coverage;
        this.controller = vscode.tests.createTestController("nanyx", "Nanyx");
        this.roots = new Map();
        this.ioTag = new vscode.TestTag("io");
        this.crashesTag = new vscode.TestTag("crashes");
        this.lensesChanged = new vscode.EventEmitter();
        this.onDidChangeCodeLenses = this.lensesChanged.event;
        this.listed = new vscode.EventEmitter();
        /** Fires once the tests are listed again, for what shows how many there are, as the Live mode view does. */
        this.onDidList = this.listed.event;
        this.disposables = [];
        /** The files changed since the last listing, and whether everything is to be listed again. */
        this.changed = new Set();
        this.everything = false;
        /** The last listing of each package and script, by what `nanyx test` is given. */
        this.listings = new Map();
        /** The refresh running last, and what cancels its listings, which a newer one does. */
        this.generation = 0;
        /** What `nanyx test --help` says, by each compiler's executable, which tells the options it has (see `testHas`). */
        this.testHelp = new Map();
        this.controller.resolveHandler = async (item) => {
            if (!item) {
                await this.refresh();
            }
        };
        this.controller.refreshHandler = () => this.refresh();
        // Run and Run with Coverage can run continuously, re-running on each save what the change reaches (see
        // `runContinuously`); Debug can't.
        this.runProfile = this.controller.createRunProfile("Run", vscode.TestRunProfileKind.Run, async (request, token) => {
            await (request.continuous ? this.runContinuously(request, token) : this.run(request, token));
        }, true);
        this.runProfile.supportsContinuousRun = true;
        this.controller.createRunProfile("Debug", vscode.TestRunProfileKind.Debug, async (request, token) => {
            await this.run(request, token, false, true);
        }, true);
        // VS Code's coverage view of a run, beside the marks every run that records coverage draws (see `CoverageView`).
        const coverageProfile = this.controller.createRunProfile("Run with Coverage", vscode.TestRunProfileKind.Coverage, async (request, token) => {
            await (request.continuous ? this.runContinuously(request, token) : this.run(request, token, false, false, true));
        }, true);
        coverageProfile.supportsContinuousRun = true;
        const statements = (file, id) => this.coverage.model.statementsOf(file, id).map((statement) => new vscode.StatementCoverage(statement.executed, rangeOf(statement.range)));
        coverageProfile.loadDetailedCoverage = async (_run, fileCoverage) => fileCoverage instanceof NanyxFileCoverage ? statements(fileCoverage.file) : [];
        coverageProfile.loadDetailedCoverageForTest = async (_run, fileCoverage, test) => fileCoverage instanceof NanyxFileCoverage ? statements(fileCoverage.file, test.id) : [];
        const watcher = vscode.workspace.createFileSystemWatcher("**/*.{nyx,nyxp}");
        const later = (uri) => this.refreshLater(uri.fsPath);
        this.disposables.push(this.controller, this.lensesChanged, this.listed, watcher, watcher.onDidChange(later), watcher.onDidCreate(later), watcher.onDidDelete(later), vscode.workspace.onDidOpenTextDocument((document) => document.languageId === "nanyx" && document.uri.scheme === "file" && later(document.uri)), vscode.languages.registerCodeLensProvider({ language: "nanyx" }, this), vscode.commands.registerCommand(exports.COMMAND_RUN_TEST, (id) => this.runOne(id)), vscode.commands.registerCommand(exports.COMMAND_DEBUG_TEST, (id) => this.runOne(id, true)), vscode.workspace.onDidChangeConfiguration((event) => {
            if (event.affectsConfiguration("nanyx.testing.coverage") && !coverageWanted()) {
                this.coverage.clear();
            }
        }));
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
        this.listed.fire();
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
                if (!(0, tests_1.isRow)(test)) {
                    moduleItem.children.add(testItem((0, tests_1.testId)(root.target, test.name), test.test));
                    continue;
                }
                const ofCase = (0, tests_1.testId)(root.target, (0, tests_1.caseTestOf)(test));
                const caseItem = moduleItem.children.get(ofCase) ?? testItem(ofCase, test.test);
                moduleItem.children.add(caseItem);
                const rowItem = testItem((0, tests_1.testId)(root.target, test.name), (0, tests_1.rowLabel)(test.row));
                rowItem.description = test.values ?? undefined;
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
    /** Has `runner` serve continuous runs: live mode, which keeps a task for each script's or package's tests. */
    serveContinuousRuns(runner) {
        this.continuousRunner = runner;
    }
    /**
     * Runs what `request` chooses continuously, until `token` is cancelled, as the Testing view's eye button asks: for each
     * script or package it chooses from, live mode's task for its tests runs once and then on each save, running what the
     * change reaches, and reports, each run a run of its own, only the tests it includes.
     */
    async runContinuously(request, token) {
        const runner = this.continuousRunner;
        const targets = [...this.chosenByRoot(request).keys()].map((id) => this.roots.get(id)?.target).filter((target) => target !== undefined);
        if (!runner || targets.length === 0) {
            return;
        }
        await Promise.all(targets.map((target) => runner(target, { request }, token)));
    }
    /**
     * Turns the eye button on for the tests of `target`, a script or a package's directory, as clicking it does, through
     * VS Code's own command, so that VS Code starts a continuous run of them, which live mode serves (see
     * `LiveMode.runContinuously`). The command, the profile's number and VS Code's ID of the item aren't part of VS Code's
     * API, so this gives whether it could make the call: not when the command isn't there, or the profile has no number,
     * or the target isn't listed. Whether VS Code then started the run, the caller sees from the run starting.
     */
    async turnOnContinuousRun(target) {
        const profileId = this.runProfile.profileId;
        const item = this.controller.items.get((0, tests_1.rootId)(target));
        if (typeof profileId !== "number" || !item || !(await vscode.commands.getCommands(true)).includes(startContinuousRun)) {
            return false;
        }
        try {
            await vscode.commands.executeCommand(startContinuousRun, { controllerId: this.controller.id, profileId }, [{ extId: (0, tests_1.vscodeTestId)(this.controller.id, [item.id]) }]);
            return true;
        }
        catch {
            return false;
        }
    }
    /** Turns the eye button off for the tests of `target`, as `turnOnContinuousRun` turned it on, if VS Code has the command. */
    async turnOffContinuousRun(target) {
        if (!(await vscode.commands.getCommands(true)).includes(stopContinuousRun)) {
            return;
        }
        try {
            await vscode.commands.executeCommand(stopContinuousRun, [{ extId: (0, tests_1.vscodeTestId)(this.controller.id, [(0, tests_1.rootId)(target)]) }]);
        }
        catch {
            // The continuous run is ended from live mode's side all the same.
        }
    }
    /**
     * Whether a run with the compiler `executable` records coverage: when the user wants it (`nanyx.testing.coverage`)
     * or asked for it (`requested`, the Coverage profile), and the compiler can, as its `nanyx test --help` says, asked
     * once.
     */
    async recordsCoverage(executable, requested = false) {
        return (requested || coverageWanted()) && (await this.testHas(executable, "--coverage"));
    }
    /**
     * Whether live mode's task for tests runs what a change reaches, with the compiler `executable`: when runs record
     * coverage (see `recordsCoverage`) and the compiler has `nanyx test --impacted`.
     */
    async runsImpacted(executable) {
        return (await this.recordsCoverage(executable)) && (await this.testHas(executable, "--impacted"));
    }
    /** Whether the compiler `executable`'s `nanyx test` has the option `option`, as its `--help` says, asked once. */
    async testHas(executable, option) {
        let help = this.testHelp.get(executable);
        if (!help) {
            help = new Promise((resolve) => (0, child_process_1.execFile)(executable, ["test", "--help"], { timeout: 30000 }, (_error, stdout, stderr) => resolve(`${stdout}${stderr}`)));
            this.testHelp.set(executable, help);
        }
        return (await help).includes(option);
    }
    /**
     * Runs what `request` chooses, a run of `nanyx test` for each package or script it chooses from, under the debugger
     * when `debug` is set, and gives how many of its tests passed and how many didn't. It records coverage when
     * `recordsCoverage` says, and with `coverageProfile` gives VS Code's coverage view each file's.
     */
    async run(request, token, filesInMemory = false, debug = false, coverageProfile = false) {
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
                    const coverage = !debug && (await this.recordsCoverage(executable, coverageProfile));
                    if (coverageProfile && !coverage) {
                        run.appendOutput("This compiler can't record coverage: nanyx test --coverage needs compiler 0.79.0 or later.\r\n");
                    }
                    const covered = await this.runRoot(executable, run, root, chosen, token, counts, filesInMemory, debug, coverage);
                    if (coverageProfile) {
                        this.addCoverage(run, root, covered);
                    }
                }
            }
        }
        finally {
            run.end();
        }
        return counts;
    }
    /** Gives VS Code's coverage view of `run` each file of `covered`, in `root`, with the tests that ran it. */
    addCoverage(run, root, covered) {
        for (const file of covered) {
            const statements = this.coverage.model.statementsOf(file);
            const tests = this.coverage.model
                .testsRunning(file)
                .map((id) => this.itemOfId(root, id))
                .filter((item) => item !== undefined);
            run.addCoverage(new NanyxFileCoverage(file, statements.filter((statement) => statement.executed).length, statements.length, tests));
        }
    }
    /** The tests written in `file`, a full path, with the root they are listed under. */
    testsIn(file) {
        for (const root of this.roots.values()) {
            const tests = root.modules
                .flatMap((module) => module.tests)
                .filter((test) => samePath((0, tests_1.positionOf)(root.directory, test.file, test.line).path, file));
            if (tests.length > 0) {
                return { root, names: tests.map((test) => test.name), io: tests.filter((test) => test.io).length };
            }
        }
        return undefined;
    }
    /** How many tests the script or package `target` has, and how many of them are `@test(#io)`, as last listed. */
    testsOfRoot(target) {
        const tests = this.roots.get((0, tests_1.rootId)(target))?.modules.flatMap((module) => module.tests) ?? [];
        return { count: tests.length, io: tests.filter((test) => test.io).length };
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
    async runRoot(executable, run, root, chosen, token, counts, filesInMemory, debug, coverage = false) {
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
        const state = { run, root, items, counts, dbgRun: this.dbg.beginRun(), diagnostics: [], ended: new Set(), covered: new Set() };
        const portFile = path.join(os.tmpdir(), `nanyx-debug-${(0, crypto_1.randomUUID)()}.port`);
        const process = (0, child_process_1.spawn)(executable, debug ? (0, tests_1.debugRunArguments)(root.target, selection, portFile) : (0, tests_1.runArguments)(root.target, selection, filesInMemory, coverage), {
            cwd: root.directory,
            env: (0, tests_1.runEnvironment)(process_1.env)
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
        return state.covered;
    }
    /**
     * Makes the tests the run `state`, of a whole script's or package's watch, reports those of `impacted`, as its `start`
     * says, or all of them without it, each of them a continuous run includes, and enqueues them.
     */
    reportTests(state, impacted) {
        const { run, root, items, included } = state;
        items.clear();
        const all = root.modules.flatMap((module) => module.tests).map((test) => test.name);
        for (const name of (0, tests_1.reportedTests)(impacted, all, included && ((name) => (0, tests_1.isUnder)(this.itemOf(root, name), included)))) {
            const item = this.itemOf(root, name);
            items.set(name, item);
            item && run.enqueued(item);
        }
    }
    /** Shows what the line `line` of `nanyx test --format json` says in the run `state`. */
    take(state, line) {
        const { run, root, items, counts } = state;
        const event = (0, tests_1.parseLine)(line);
        switch (event?.type) {
            case "diagnostic":
                state.diagnostics.push(event);
                break;
            case "points":
                this.coverage.model.setPoints(root.directory, event);
                event.files.forEach((file) => state.covered.add((0, tests_1.positionOf)(root.directory, file.file, 1).path));
                this.coverage.changed(state.covered);
                break;
            case "start":
                state.started = true;
                run.appendOutput(`Running ${event.tests} tests in ${event.name}${event.deferredErrors > 0 ? ` with ${event.deferredErrors} deferred errors` : ""}, with seed ${event.seed}\r\n`);
                // A run of a whole script's or package's tests says which a change reaches: they are the run's, of those a
                // continuous run on some tests includes. A compiler without `--impacted` runs them all.
                if (state.impactedOnly) {
                    this.reportTests(state, event.impacted);
                }
                items.forEach((item) => item && run.started(item));
                break;
            case "coverage":
                this.coverage.changed([...state.covered, ...this.coverage.model.setCarried(root.directory, event, (name) => (0, tests_1.testId)(root.target, name))]);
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
                if (event.covered) {
                    this.coverage.model.setTest((0, tests_1.testId)(root.target, event.name), event.name, root.directory, event, (0, tests_1.resultOf)(event).message ?? "It failed");
                    this.coverage.changed(state.covered);
                }
                break;
            case "summary":
                if (!event.built) {
                    // A whole script's or package's watch whose tests didn't build has no `start` to say which a change reaches,
                    // so each it would report is marked errored, as a run of them all is, and not left out.
                    if (state.impactedOnly && !state.started) {
                        this.reportTests(state, undefined);
                    }
                    const message = new vscode.TestMessage((0, tests_1.buildFailureMessage)(state.diagnostics));
                    items.forEach((item) => item && run.errored(item, message));
                }
                break;
        }
    }
    /**
     * What live mode's task for the tests written in `file`, a full path, tells of each run of its watch, `nanyx test
     * --watch --format json`: each is a run of the Testing view of the file's tests, as last listed when it starts, their
     * `dbg` values shown in the editor, and a test it didn't report, as one a run stopped before, is skipped. With
     * `wholeRoot`, `file` is a script or a package's directory, whose watch runs what a change reaches
     * (`nanyx test --watch --impacted`), and each run's tests are those its `start` names.
     */
    liveWatch(file, wholeRoot = false, continuous = () => undefined) {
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
                const root = wholeRoot ? this.roots.get((0, tests_1.rootId)(file)) : undefined;
                const found = wholeRoot ? root && { root, names: [] } : this.testsIn(file);
                if (!found) {
                    return;
                }
                const items = new Map(found.names.map((name) => [name, this.itemOf(found.root, name)]));
                // A request of its own for each run, of what the continuous run on includes, if one is on, or else of the tests.
                // Not the continuous run's own request: VS Code keeps one result for a request until its run handler returns,
                // which a continuous run's doesn't while the eye is on, and each run made with it is a task of that result, whose
                // state for a test is the worst any task gave it, so that a test failed once would stay failed.
                const serving = continuous();
                const request = serving
                    ? new vscode.TestRunRequest(serving.request.include, serving.request.exclude, serving.request.profile)
                    : new vscode.TestRunRequest([...items.values()].filter((item) => item !== undefined));
                const run = this.controller.createTestRun(request, `Live: ${path.basename(file)}`, false);
                items.forEach((item) => item && run.enqueued(item));
                current = {
                    run,
                    root: found.root,
                    items,
                    counts: { passed: 0, failed: 0 },
                    dbgRun: this.dbg.beginRun(),
                    diagnostics: [],
                    ended: new Set(),
                    covered: new Set(),
                    impactedOnly: wholeRoot,
                    included: serving?.request.include && new Set(serving.request.include.map((item) => item.id))
                };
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
        return this.itemOfId(root, (0, tests_1.testId)(root.target, name));
    }
    /** The item of the test whose ID is `id` in `root`. */
    itemOfId(root, id) {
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
        // A failed `assert(a == b)` shows what was expected beside what came back, as a diff.
        const message = result.diff
            ? vscode.TestMessage.diff(result.message ?? "It failed", result.diff.expected, result.diff.actual)
            : new vscode.TestMessage(result.message ?? "It failed");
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