import { execFile, spawn } from "child_process";
import { randomUUID } from "crypto";
import * as fs from "fs";
import * as os from "os";
import { LanguageClient } from "vscode-languageclient/node";
import * as path from "path";
import { env } from "process";
import * as vscode from "vscode";
import { PointRange } from "./testCoverage";
import { CoverageView } from "./coverageView";
import { testHits } from "./dbgValues";
import { DbgView } from "./dbgView";
import { portWritten } from "./debugger";
import {
  buildFailureMessage,
  caseTestOf,
  chosenNames,
  debugFailure,
  debugRunArguments,
  DiagnosticEvent,
  failureShownAs,
  hasEntry,
  isListed,
  isRow,
  isUnder,
  LineSplitter,
  ListedTest,
  Listing,
  ListingError,
  ListingFailure,
  mapLimited,
  ModuleTests,
  moduleId,
  modulesOf,
  ownerOf,
  parseLine,
  positionOf,
  reportedTests,
  resultOf,
  rootId,
  rowLabel,
  runArguments,
  runEnvironment,
  selectionOf,
  testId,
  TestRunEvent,
  vscodeTestId
} from "./tests";

/** How many packages the language server is asked to list at once: each is a check, so more would hold up its other answers. */
const listingsAtOnce = 2;

/** What the language server's `nanyx/tests` gives: a package's or a script's tests, and why it couldn't read one. */
interface ServerListing {
  built: boolean;
  tests: ListedTest[];
  error?: string;
  manifest?: string;
  errors?: ListingError[];
}

/** The command a "Run test" link runs, with the test item's ID. */
export const COMMAND_RUN_TEST = "nanyx.runTest";

/** The command a "Debug test" link runs, with the test item's ID. */
export const COMMAND_DEBUG_TEST = "nanyx.debugTest";

/** How long a debug run waits for `nanyx test --debug` to say which port it listens on: long enough for a first build. */
const listenWithin = 120_000;

/** How many of a run's tests passed, and how many didn't. */
export interface TestCounts {
  passed: number;
  failed: number;
}

/** The text of `file`, or `fallback` when it can't be read. */
function readOr(file: string, fallback: string): string {
  try {
    return fs.readFileSync(file, "utf8");
  } catch {
    return fallback;
  }
}

/** What live mode's task for a file's tests tells the explorer of each run of its watch (see `TestExplorer.liveWatch`). */
export interface LiveTestWatch {
  started(): void;
  /** A line the watch wrote to stdout. */
  line(line: string): void;
  /** How many of the run's tests passed and how many didn't; none when the file had no tests to run. */
  ended(): TestCounts | undefined;
}

/**
 * Whether `a` and `b` are the same file's path, as VS Code reads paths: on Windows, a drive letter written in either
 * case, as the compiler and the editor may write it, is the same drive.
 */
function samePath(a: string, b: string): boolean {
  return vscode.Uri.file(a).fsPath === vscode.Uri.file(b).fsPath;
}

/** Whether the user wants test runs to record coverage (`nanyx.testing.coverage`). */
function coverageWanted(): boolean {
  return vscode.workspace.getConfiguration("nanyx").get<boolean>("testing.coverage", true);
}

/** `range`, a coverage point's, as VS Code's. */
function rangeOf(range: PointRange): vscode.Range {
  return new vscode.Range(range.startLine, range.startCharacter, range.endLine, range.endCharacter);
}

/** A file's coverage in VS Code's coverage view, which knows the file it is of, to give its statements when asked. */
class NanyxFileCoverage extends vscode.FileCoverage {
  constructor(readonly file: string, covered: number, total: number, includesTests: vscode.TestItem[]) {
    super(vscode.Uri.file(file), new vscode.TestCoverageCount(covered, total), undefined, undefined, includesTests);
  }
}

/**
 * A continuous run the Testing view asked for (its eye button): each run of the watch that serves it is a run of its
 * request, reporting only the tests it includes.
 */
export interface ContinuousRun {
  request: vscode.TestRunRequest;
}

/**
 * What serves a continuous run of the tests of `target`, a script or a package's directory, until `token` is
 * cancelled: live mode's task for them (see `LiveMode.runContinuously`).
 */
export type ContinuousRunner = (target: string, continuous: ContinuousRun, token: vscode.CancellationToken) => Promise<void>;

/**
 * VS Code's own commands that turn a continuous run on and off for test items, as the eye button does, which an
 * extension can call though they aren't part of its API (see `TestExplorer.turnOnContinuousRun`).
 */
const startContinuousRun = "testing.startContinuousRunFromExtension";
const stopContinuousRun = "testing.stopContinuousRunFromExtension";

/** A run of `nanyx test --format json` that the explorer shows, as its lines arrive. */
interface RunState {
  run: vscode.TestRun;
  root: Root;
  /** The run's tests' items, by full name. */
  items: Map<string, vscode.TestItem | undefined>;
  counts: TestCounts;
  /** The run of the editor's `dbg` values its tests' replace. */
  dbgRun: number;
  diagnostics: DiagnosticEvent[];
  /** The tests it has reported, by full name. */
  ended: Set<string>;
  /** The files whose coverage points it reported, with `--coverage`. */
  covered: Set<string>;
  /** Whether its tests are those its `start` says a change reaches (`--impacted`), not those it was asked to run. */
  impactedOnly?: boolean;
  /** Whether its `start` has come. */
  started?: boolean;
  /** For a continuous run on some tests, the IDs of the items its request includes, whose tests it reports. */
  included?: Set<string>;
}

/** What the explorer knows of a package, or a script: where `nanyx test` runs it, and its modules' tests. */
interface Root {
  /** What `nanyx test` is given: the package's directory, or the script. */
  target: string;
  /** The directory its places are named from. */
  directory: string;
  modules: ModuleTests[];
}

/**
 * The test explorer: the tests of each package in the workspace, and of each script open outside one, as
 * `nanyx test --list --format json` lists them, refreshed when a `.nyx` or `.nyxp` file is saved, created or deleted;
 * runs of a test, a module's tests or a package's, through `nanyx test --format json`; and a "Run test" link above
 * each test (see `tests.ts` for the model, which is tested apart from VS Code).
 */
export class TestExplorer implements vscode.Disposable, vscode.CodeLensProvider {
  private readonly controller = vscode.tests.createTestController("nanyx", "Nanyx");
  private readonly roots = new Map<string, Root>();
  private readonly ioTag = new vscode.TestTag("io");
  private readonly crashesTag = new vscode.TestTag("crashes");
  private readonly lensesChanged = new vscode.EventEmitter<void>();
  readonly onDidChangeCodeLenses = this.lensesChanged.event;
  private readonly listed = new vscode.EventEmitter<void>();
  /** Fires once the tests are listed again, for what shows how many there are, as the Live mode view does. */
  readonly onDidList = this.listed.event;
  private readonly disposables: vscode.Disposable[] = [];
  private refreshTimer: NodeJS.Timeout | undefined;
  /** The files changed since the last listing, and whether everything is to be listed again. */
  private readonly changed = new Set<string>();
  private everything = false;
  /** The last listing of each package and script, by what `nanyx test` is given. */
  private readonly listings = new Map<string, { target: string; directory: string; listing: Listing }>();
  /** The refresh running last, and what cancels its listings, which a newer one does. */
  private generation = 0;
  private listingsCancelled: vscode.CancellationTokenSource | undefined;
  /** The Run profile, which a continuous run that live tests turn on runs with (see `turnOnContinuousRun`). */
  private readonly runProfile: vscode.TestRunProfile;
  /** What serves a continuous run, once live mode has said (see `serveContinuousRuns`). */
  private continuousRunner: ContinuousRunner | undefined;
  /** What `nanyx test --help` says, by each compiler's executable, which tells the options it has (see `testHas`). */
  private readonly testHelp = new Map<string, Promise<string>>();

  constructor(
    private readonly compiler: () => string | undefined,
    private readonly client: () => LanguageClient | undefined,
    private readonly log: (message: string) => void,
    private readonly dbg: DbgView,
    private readonly coverage: CoverageView
  ) {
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
    const statements = (file: string, id?: string) =>
      this.coverage.model.statementsOf(file, id).map((statement) => new vscode.StatementCoverage(statement.executed, rangeOf(statement.range)));
    coverageProfile.loadDetailedCoverage = async (_run, fileCoverage) =>
      fileCoverage instanceof NanyxFileCoverage ? statements(fileCoverage.file) : [];
    coverageProfile.loadDetailedCoverageForTest = async (_run, fileCoverage, test) =>
      fileCoverage instanceof NanyxFileCoverage ? statements(fileCoverage.file, test.id) : [];
    const watcher = vscode.workspace.createFileSystemWatcher("**/*.{nyx,nyxp}");
    const later = (uri: vscode.Uri) => this.refreshLater(uri.fsPath);
    this.disposables.push(
      this.controller,
      this.lensesChanged,
      this.listed,
      watcher,
      watcher.onDidChange(later),
      watcher.onDidCreate(later),
      watcher.onDidDelete(later),
      vscode.workspace.onDidOpenTextDocument((document) => document.languageId === "nanyx" && document.uri.scheme === "file" && later(document.uri)),
      vscode.languages.registerCodeLensProvider({ language: "nanyx" }, this),
      vscode.commands.registerCommand(COMMAND_RUN_TEST, (id: string) => this.runOne(id)),
      vscode.commands.registerCommand(COMMAND_DEBUG_TEST, (id: string) => this.runOne(id, true)),
      vscode.workspace.onDidChangeConfiguration((event) => {
        if (event.affectsConfiguration("nanyx.testing.coverage") && !coverageWanted()) {
          this.coverage.clear();
        }
      })
    );
  }

  dispose(): void {
    clearTimeout(this.refreshTimer);
    this.disposables.forEach((disposable) => disposable.dispose());
  }

  /**
   * Lists again, a moment after a file changes, the tests of the package or script it is in, once for several changes
   * together; with no file, every package's and script's.
   */
  refreshLater(file?: string): void {
    if (file === undefined) {
      this.everything = true;
    } else if (isListed(file, (vscode.workspace.workspaceFolders ?? []).map((folder) => folder.uri.fsPath))) {
      this.changed.add(file);
    } else {
      // A file in a directory whose packages aren't listed, as another worktree's, changes nothing listed.
      return;
    }
    clearTimeout(this.refreshTimer);
    this.refreshTimer = setTimeout(() => void this.refresh(false), 1000);
  }

  /** Lists again now the tests of the package or script `file` is in, and of any not listed yet, as a save in live mode does. */
  relist(file: string): Promise<void> {
    this.changed.add(file);
    return this.refresh(false);
  }

  /**
   * Lists the tests of each package in the workspace, and of each script open outside one: every one's when `all` is
   * set, as the view's refresh button asks, or else those of the packages and scripts files have changed in since, and
   * of any not listed yet. At most `listingsAtOnce` run at once, and a refresh stops those of the one before.
   */
  async refresh(all = true): Promise<void> {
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
    const directories = manifests.map((manifest) => manifest.fsPath).filter((manifest) => isListed(manifest, folders)).map((manifest) => path.dirname(manifest));
    const scripts = vscode.workspace.textDocuments
      .filter((document) => document.languageId === "nanyx" && document.uri.scheme === "file" && document.fileName.endsWith(".nyx"))
      .map((document) => document.fileName)
      .filter((file) => !directories.some((directory) => file.startsWith(directory + path.sep)));
    const targets = [
      ...directories.map((directory) => ({ target: directory, directory })),
      ...scripts.map((script) => ({ target: script, directory: path.dirname(script) }))
    ];
    const names = targets.map(({ target }) => target);
    const owners = new Set(changed.map((file) => ownerOf(file, names)));
    const stale = targets.filter(({ target }) => everything || owners.has(target) || !this.listings.has(target));
    const found = await mapLimited(stale, listingsAtOnce, async (target) =>
      generation === this.generation ? { ...target, listing: await this.list(client, target.target, cancelled.token) } : undefined
    );
    // A newer refresh has stopped this one's listings, and shows its own.
    if (generation !== this.generation) {
      return;
    }
    found.forEach((each) => each && this.listings.set(each.target, each));
    [...this.listings.keys()].filter((target) => !names.includes(target)).forEach((target) => this.listings.delete(target));
    this.roots.clear();
    const items: vscode.TestItem[] = [];
    for (const { target, directory, listing } of this.listings.values()) {
      if (listing.failure) {
        items.push(this.failedItem(target, listing.failure));
        continue;
      }
      if (listing.tests.length === 0) {
        continue;
      }
      const root: Root = { target, directory, modules: modulesOf(listing.tests) };
      this.roots.set(rootId(target), root);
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
  private async list(client: LanguageClient, target: string, token: vscode.CancellationToken): Promise<Listing> {
    try {
      const listed = await client.sendRequest<ServerListing>("nanyx/tests", { target }, token);
      if (listed.error) {
        this.log(`Listing the tests of ${target}: ${listed.error}`);
      }
      const failure: ListingFailure | undefined = listed.error
        ? { error: listed.error, manifest: listed.manifest ?? undefined, errors: listed.errors ?? [] }
        : undefined;
      return { built: listed.built, tests: listed.tests, failure };
    } catch (error) {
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
  private rootItem(root: Root): vscode.TestItem {
    const item = this.controller.createTestItem(rootId(root.target), path.basename(root.target), vscode.Uri.file(root.target));
    for (const module of root.modules) {
      const moduleItem = this.controller.createTestItem(moduleId(root.target, module.module), module.module);
      for (const test of module.tests) {
        const at = positionOf(root.directory, test.file, test.line, test.column);
        const testItem = (id: string, label: string) => {
          const created = this.controller.createTestItem(id, label, vscode.Uri.file(at.path));
          created.range = new vscode.Range(at.line, at.character, at.line, at.character);
          created.tags = [...(test.io ? [this.ioTag] : []), ...(test.crashes ? [this.crashesTag] : [])];
          return created;
        };
        if (!isRow(test)) {
          moduleItem.children.add(testItem(testId(root.target, test.name), test.test));
          continue;
        }
        const ofCase = testId(root.target, caseTestOf(test));
        const caseItem = moduleItem.children.get(ofCase) ?? testItem(ofCase, test.test);
        moduleItem.children.add(caseItem);
        const rowItem = testItem(testId(root.target, test.name), rowLabel(test.row));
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
  private failedItem(target: string, failure: ListingFailure): vscode.TestItem {
    const shown = failureShownAs(failure);
    const item = this.controller.createTestItem(rootId(target), path.basename(target), shown.place && vscode.Uri.file(shown.place.path));
    if (shown.place) {
      item.range = new vscode.Range(shown.place.line, shown.place.character, shown.place.line, shown.place.character);
    }
    item.description = shown.description;
    item.error = shown.message;
    return item;
  }

  /** A "Run test" link and a "Debug test" link above each test of `document`. */
  provideCodeLenses(document: vscode.TextDocument): vscode.CodeLens[] {
    const lenses: vscode.CodeLens[] = [];
    this.controller.items.forEach((root) =>
      root.children.forEach((module) =>
        module.children.forEach((test) => {
          if (test.uri?.fsPath === document.uri.fsPath && test.range) {
            lenses.push(
              new vscode.CodeLens(test.range, { title: "Run test", command: COMMAND_RUN_TEST, arguments: [test.id] }),
              new vscode.CodeLens(test.range, { title: "Debug test", command: COMMAND_DEBUG_TEST, arguments: [test.id] })
            );
          }
        })
      )
    );
    return lenses;
  }

  /** Runs the test whose item has the ID `id`, as its "Run test" link does, or debugs it, as its "Debug test" link does. */
  private async runOne(id: string, debug = false): Promise<void> {
    let found: vscode.TestItem | undefined;
    this.controller.items.forEach((root) => root.children.forEach((module) => (found ??= module.children.get(id))));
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
  debugFile(file: string): boolean {
    const found = this.testsIn(file);
    const text = vscode.workspace.textDocuments.find((document) => document.fileName === file)?.getText() ?? readOr(file, "");
    if (!found || hasEntry(text)) {
      return false;
    }
    const items = found.names.map((name) => this.itemOf(found.root, name)).filter((item): item is vscode.TestItem => item !== undefined);
    const cancel = new vscode.CancellationTokenSource();
    void this.run(new vscode.TestRunRequest(items), cancel.token, false, true).finally(() => cancel.dispose());
    return true;
  }

  /** Has `runner` serve continuous runs: live mode, which keeps a task for each script's or package's tests. */
  serveContinuousRuns(runner: ContinuousRunner): void {
    this.continuousRunner = runner;
  }

  /**
   * Runs what `request` chooses continuously, until `token` is cancelled, as the Testing view's eye button asks: for each
   * script or package it chooses from, live mode's task for its tests runs once and then on each save, running what the
   * change reaches, and reports, each run a run of its own, only the tests it includes.
   */
  private async runContinuously(request: vscode.TestRunRequest, token: vscode.CancellationToken): Promise<void> {
    const runner = this.continuousRunner;
    const targets = [...this.chosenByRoot(request).keys()].map((id) => this.roots.get(id)?.target).filter((target): target is string => target !== undefined);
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
  async turnOnContinuousRun(target: string): Promise<boolean> {
    const profileId = (this.runProfile as unknown as { profileId?: unknown }).profileId;
    const item = this.controller.items.get(rootId(target));
    if (typeof profileId !== "number" || !item || !(await vscode.commands.getCommands(true)).includes(startContinuousRun)) {
      return false;
    }
    try {
      await vscode.commands.executeCommand(startContinuousRun, { controllerId: this.controller.id, profileId }, [{ extId: vscodeTestId(this.controller.id, [item.id]) }]);
      return true;
    } catch {
      return false;
    }
  }

  /** Turns the eye button off for the tests of `target`, as `turnOnContinuousRun` turned it on, if VS Code has the command. */
  async turnOffContinuousRun(target: string): Promise<void> {
    if (!(await vscode.commands.getCommands(true)).includes(stopContinuousRun)) {
      return;
    }
    try {
      await vscode.commands.executeCommand(stopContinuousRun, [{ extId: vscodeTestId(this.controller.id, [rootId(target)]) }]);
    } catch {
      // The continuous run is ended from live mode's side all the same.
    }
  }

  /**
   * Whether a run with the compiler `executable` records coverage: when the user wants it (`nanyx.testing.coverage`)
   * or asked for it (`requested`, the Coverage profile), and the compiler can, as its `nanyx test --help` says, asked
   * once.
   */
  async recordsCoverage(executable: string, requested = false): Promise<boolean> {
    return (requested || coverageWanted()) && (await this.testHas(executable, "--coverage"));
  }

  /**
   * Whether live mode's task for tests runs what a change reaches, with the compiler `executable`: when runs record
   * coverage (see `recordsCoverage`) and the compiler has `nanyx test --impacted`.
   */
  async runsImpacted(executable: string): Promise<boolean> {
    return (await this.recordsCoverage(executable)) && (await this.testHas(executable, "--impacted"));
  }

  /** Whether the compiler `executable`'s `nanyx test` has the option `option`, as its `--help` says, asked once. */
  private async testHas(executable: string, option: string): Promise<boolean> {
    let help = this.testHelp.get(executable);
    if (!help) {
      help = new Promise<string>((resolve) =>
        execFile(executable, ["test", "--help"], { timeout: 30_000 }, (_error, stdout, stderr) => resolve(`${stdout}${stderr}`))
      );
      this.testHelp.set(executable, help);
    }
    return (await help).includes(option);
  }

  /**
   * Runs what `request` chooses, a run of `nanyx test` for each package or script it chooses from, under the debugger
   * when `debug` is set, and gives how many of its tests passed and how many didn't. It records coverage when
   * `recordsCoverage` says, and with `coverageProfile` gives VS Code's coverage view each file's.
   */
  private async run(request: vscode.TestRunRequest, token: vscode.CancellationToken, filesInMemory = false, debug = false, coverageProfile = false): Promise<TestCounts> {
    const executable = this.compiler();
    const run = this.controller.createTestRun(request);
    const counts: TestCounts = { passed: 0, failed: 0 };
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
    } finally {
      run.end();
    }
    return counts;
  }

  /** Gives VS Code's coverage view of `run` each file of `covered`, in `root`, with the tests that ran it. */
  private addCoverage(run: vscode.TestRun, root: Root, covered: Set<string>): void {
    for (const file of covered) {
      const statements = this.coverage.model.statementsOf(file);
      const tests = this.coverage.model
        .testsRunning(file)
        .map((id) => this.itemOfId(root, id))
        .filter((item): item is vscode.TestItem => item !== undefined);
      run.addCoverage(new NanyxFileCoverage(file, statements.filter((statement) => statement.executed).length, statements.length, tests));
    }
  }

  /** The tests written in `file`, a full path, with the root they are listed under. */
  private testsIn(file: string): { root: Root; names: string[]; io: number } | undefined {
    for (const root of this.roots.values()) {
      const tests = root.modules
        .flatMap((module) => module.tests)
        .filter((test) => samePath(positionOf(root.directory, test.file, test.line).path, file));
      if (tests.length > 0) {
        return { root, names: tests.map((test) => test.name), io: tests.filter((test) => test.io).length };
      }
    }
    return undefined;
  }

  /** How many tests the script or package `target` has, and how many of them are `@test(#io)`, as last listed. */
  testsOfRoot(target: string): { count: number; io: number } {
    const tests = this.roots.get(rootId(target))?.modules.flatMap((module) => module.tests) ?? [];
    return { count: tests.length, io: tests.filter((test) => test.io).length };
  }

  /** How many tests are written in `file`, a full path, and how many of them are `@test(#io)`, as last listed. */
  testsOf(file: string): { count: number; io: number } {
    const found = this.testsIn(file);
    return { count: found?.names.length ?? 0, io: found?.io ?? 0 };
  }

  /** The items `request` chooses, by the root they are in: every root when it chooses none. */
  private chosenByRoot(request: vscode.TestRunRequest): Map<string, vscode.TestItem[]> {
    const chosen = new Map<string, vscode.TestItem[]>();
    const all: vscode.TestItem[] = [];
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
  private async runRoot(
    executable: string,
    run: vscode.TestRun,
    root: Root,
    chosen: vscode.TestItem[],
    token: vscode.CancellationToken,
    counts: TestCounts,
    filesInMemory: boolean,
    debug: boolean,
    coverage = false
  ): Promise<Set<string>> {
    const rootChosen = chosen.some((item) => item.id === rootId(root.target));
    const chosenModules = root.modules.filter((module) => chosen.some((item) => item.id === moduleId(root.target, module.module))).map((module) => module.module);
    const chosenTests = chosenNames(
      root.modules.flatMap((module) => module.tests),
      (name) => chosen.some((item) => item.id === testId(root.target, name))
    );
    const selection = selectionOf(rootChosen, root.modules, chosenModules, chosenTests);
    const tests = root.modules
      .flatMap((module) => module.tests)
      .filter((test) => selection.kind === "all" || (selection.kind === "module" ? test.module === selection.module : selection.names.includes(test.name)));
    const items = new Map(tests.map((test) => [test.name, this.itemOf(root, test.name)] as const));
    items.forEach((item) => item && run.enqueued(item));

    // The values of the tests' dbgs replace those of the run before, in each file they reach.
    const state: RunState = { run, root, items, counts, dbgRun: this.dbg.beginRun(), diagnostics: [], ended: new Set(), covered: new Set() };
    const portFile = path.join(os.tmpdir(), `nanyx-debug-${randomUUID()}.port`);
    const process = spawn(executable, debug ? debugRunArguments(root.target, selection, portFile) : runArguments(root.target, selection, filesInMemory, coverage), {
      cwd: root.directory,
      env: runEnvironment(env)
    });
    const cancelled = token.onCancellationRequested(() => process.kill());
    const splitter = new LineSplitter();
    const take = (line: string) => this.take(state, line);
    process.stdout.setEncoding("utf8");
    process.stdout.on("data", (chunk: string) => splitter.push(chunk).forEach(take));
    let errors = "";
    process.stderr.setEncoding("utf8");
    process.stderr.on("data", (chunk: string) => (errors += chunk));
    process.on("error", (error) => (errors += error.message));
    let closed = false;
    const exited = new Promise<void>((resolve) => {
      process.on("close", () => resolve());
      process.on("error", () => resolve());
    }).then(() => {
      closed = true;
    });
    let refused: string | undefined;
    let listened = false;
    if (debug) {
      const written = await portWritten(portFile, listenWithin, () => closed);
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
      } else {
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
      const why = debugFailure(state.diagnostics, refused, errors);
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
  private reportTests(state: RunState, impacted: string[] | undefined): void {
    const { run, root, items, included } = state;
    items.clear();
    const all = root.modules.flatMap((module) => module.tests).map((test) => test.name);
    for (const name of reportedTests(impacted, all, included && ((name) => isUnder(this.itemOf(root, name), included)))) {
      const item = this.itemOf(root, name);
      items.set(name, item);
      item && run.enqueued(item);
    }
  }

  /** Shows what the line `line` of `nanyx test --format json` says in the run `state`. */
  private take(state: RunState, line: string): void {
    const { run, root, items, counts } = state;
    const event = parseLine(line);
    switch (event?.type) {
      case "diagnostic":
        state.diagnostics.push(event);
        break;
      case "points":
        this.coverage.model.setPoints(root.directory, event);
        event.files.forEach((file) => state.covered.add(positionOf(root.directory, file.file, 1).path));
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
        this.coverage.changed([...state.covered, ...this.coverage.model.setCarried(root.directory, event, (name) => testId(root.target, name))]);
        break;
      case "test":
        state.ended.add(event.name);
        this.show(run, root, items.get(event.name), event);
        if (event.outcome === "passed") {
          counts.passed++;
        } else {
          counts.failed++;
        }
        if (event.dbg && event.dbg.length > 0) {
          this.dbg.add(state.dbgRun, testHits(root.directory, event.dbg));
        }
        if (event.covered) {
          this.coverage.model.setTest(testId(root.target, event.name), event.name, root.directory, event, resultOf(event).message ?? "It failed");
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
          const message = new vscode.TestMessage(buildFailureMessage(state.diagnostics));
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
  liveWatch(file: string, wholeRoot = false, continuous: () => ContinuousRun | undefined = () => undefined): LiveTestWatch {
    let current: RunState | undefined;
    const finish = (): TestCounts | undefined => {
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
        const root = wholeRoot ? this.roots.get(rootId(file)) : undefined;
        const found = wholeRoot ? root && { root, names: [] as string[] } : this.testsIn(file);
        if (!found) {
          return;
        }
        const items = new Map(found.names.map((name) => [name, this.itemOf(found.root, name)] as const));
        // A request of its own for each run, of what the continuous run on includes, if one is on, or else of the tests.
        // Not the continuous run's own request: VS Code keeps one result for a request until its run handler returns,
        // which a continuous run's doesn't while the eye is on, and each run made with it is a task of that result, whose
        // state for a test is the worst any task gave it, so that a test failed once would stay failed.
        const serving = continuous();
        const request = serving
          ? new vscode.TestRunRequest(serving.request.include, serving.request.exclude, serving.request.profile)
          : new vscode.TestRunRequest([...items.values()].filter((item): item is vscode.TestItem => item !== undefined));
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
  private labelOf(root: Root, item: vscode.TestItem): string {
    return item.parent && item.parent.id.startsWith(testId(root.target, "")) ? `${item.parent.label} ${item.label}` : item.label;
  }

  /** The item of the test of the full name `name` in `root`: a module's child, or a row's, its test's child. */
  private itemOf(root: Root, name: string): vscode.TestItem | undefined {
    return this.itemOfId(root, testId(root.target, name));
  }

  /** The item of the test whose ID is `id` in `root`. */
  private itemOfId(root: Root, id: string): vscode.TestItem | undefined {
    let found: vscode.TestItem | undefined;
    this.controller.items.get(rootId(root.target))?.children.forEach((module) => {
      found ??= module.children.get(id);
      module.children.forEach((test) => (found ??= test.children.get(id)));
    });
    return found;
  }

  /** Shows how the test `event` ended, on its item: its state, and for a failure its message, place and stack. */
  private show(run: vscode.TestRun, root: Root, item: vscode.TestItem | undefined, event: TestRunEvent): void {
    if (!item) {
      return;
    }
    const result = resultOf(event);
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
    const place = result.place ? positionOf(root.directory, result.place.file, result.place.line, result.place.column) : undefined;
    if (place) {
      message.location = new vscode.Location(vscode.Uri.file(place.path), new vscode.Position(place.line, place.character));
    } else if (item.uri && item.range) {
      message.location = new vscode.Location(item.uri, item.range);
    }
    message.stackTrace = result.stack.map((frame) => {
      if (frame.file && frame.line) {
        const at = positionOf(root.directory, frame.file, frame.line);
        return new vscode.TestMessageStackFrame(frame.function, vscode.Uri.file(at.path), new vscode.Position(at.line, 0));
      }
      return new vscode.TestMessageStackFrame(frame.function, undefined, undefined);
    });
    run.failed(item, message);
  }
}
