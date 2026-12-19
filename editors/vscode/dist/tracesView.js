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
exports.TracesView = exports.COMMAND_REFRESH_TRACES = exports.COMMAND_UNPIN_TRACE = exports.COMMAND_PIN_TRACE = exports.COMMAND_UNPICK_TRACE = exports.COMMAND_PICK_TRACE = void 0;
const child_process_1 = require("child_process");
const fs = __importStar(require("fs"));
const path = __importStar(require("path"));
const vscode = __importStar(require("vscode"));
const dbgValues_1 = require("./dbgValues");
const entered_1 = require("./entered");
const tests_1 = require("./tests");
const traces_1 = require("./traces");
exports.COMMAND_PICK_TRACE = "nanyx.traces.pick";
exports.COMMAND_UNPICK_TRACE = "nanyx.traces.unpick";
exports.COMMAND_PIN_TRACE = "nanyx.traces.pin";
exports.COMMAND_UNPIN_TRACE = "nanyx.traces.unpin";
exports.COMMAND_REFRESH_TRACES = "nanyx.traces.refresh";
/**
 * The Traces view (#3199): the traces each project in the workspace keeps, a package's or a script's directory's at any
 * depth of its folders, by function, newest first. Picking one
 * replays it through the code as it is now (`nanyx traces replay`), showing every value it binds at the end of its line
 * as live mode does, and fading every function of the project's own files it didn't enter (see `enteredView.ts`), and
 * again at every save while it is picked; a call the trace doesn't have, where the replay stopped, is marked at its line.
 * Unpicking it clears its values and its mark and stops the fading. Pin and unpin are on each trace's row.
 */
class TracesView {
    constructor(compiler, dbg, entered) {
        this.compiler = compiler;
        this.dbg = dbg;
        this.entered = entered;
        this.changed = new vscode.EventEmitter();
        this.onDidChangeTreeData = this.changed.event;
        this.disposables = [];
        this.output = vscode.window.createOutputChannel("Nanyx traces");
        this.stoppedMark = vscode.window.createTextEditorDecorationType({
            after: { color: new vscode.ThemeColor("editorError.foreground"), margin: "0 0 0 2em", fontStyle: "italic" },
            isWholeLine: true,
            backgroundColor: new vscode.ThemeColor("diffEditor.removedLineBackground")
        });
        this.functions = [];
        const watcher = vscode.workspace.createFileSystemWatcher("**/.nanyx/traces/**/*.nyxtrace");
        this.disposables.push(this.changed, this.output, this.stoppedMark, watcher, watcher.onDidCreate(() => this.refresh()), watcher.onDidDelete(() => this.refresh()), vscode.window.registerTreeDataProvider("nanyx.traces", this), vscode.window.onDidChangeVisibleTextEditors(() => this.renderStopped()), vscode.workspace.onDidSaveTextDocument((document) => this.saved(document)), vscode.commands.registerCommand(exports.COMMAND_REFRESH_TRACES, () => this.refresh()), vscode.commands.registerCommand(exports.COMMAND_PICK_TRACE, (trace) => this.pick(trace)), vscode.commands.registerCommand(exports.COMMAND_UNPICK_TRACE, () => this.unpick()), vscode.commands.registerCommand(exports.COMMAND_PIN_TRACE, (item) => this.pin(item, true)), vscode.commands.registerCommand(exports.COMMAND_UNPIN_TRACE, (item) => this.pin(item, false)));
        this.refresh();
    }
    dispose() {
        this.disposables.forEach((disposable) => disposable.dispose());
    }
    getTreeItem(item) {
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
        const row = new vscode.TreeItem((0, traces_1.traceLabel)(trace), vscode.TreeItemCollapsibleState.None);
        row.description = [trace.pinned ? "pinned" : "", this.picked?.path === trace.path ? "picked" : ""].filter((part) => part).join(", ");
        row.tooltip = trace.path;
        row.iconPath = new vscode.ThemeIcon(this.picked?.path === trace.path ? "debug-alt" : trace.pinned ? "pinned" : "history");
        row.contextValue = trace.pinned ? "pinnedTrace" : "trace";
        row.command = { command: exports.COMMAND_PICK_TRACE, title: "Replay this trace", arguments: [trace] };
        return row;
    }
    getChildren(item) {
        if (!item) {
            return this.functions.map((traced) => ({ kind: "function", traced }));
        }
        return item.kind === "function" ? item.traced.traces.map((trace) => ({ kind: "trace", trace })) : [];
    }
    /** Lists again the traces of each project in the workspace that keeps any, at any depth of its folders. */
    async refresh() {
        const executable = this.compiler();
        if (!executable) {
            return;
        }
        const folders = (vscode.workspace.workspaceFolders ?? []).map((folder) => folder.uri.fsPath);
        // Without an exclude of its own, `findFiles` leaves out what `files.exclude` does.
        const traces = await vscode.workspace.findFiles("**/.nanyx/traces/**/*.nyxtrace");
        const projects = (0, traces_1.traceProjects)(traces.map((trace) => trace.fsPath), folders);
        const lines = await Promise.all(projects.map((project) => this.run(executable, (0, traces_1.listArguments)(), project)));
        this.functions = (0, traces_1.tracedFunctions)(lines.flatMap((output) => output.split(/\r?\n/)));
        this.changed.fire(undefined);
    }
    /** What `nanyx` with `args` wrote to its standard output, run in `cwd`; nothing if it failed to start. */
    run(executable, args, cwd) {
        return new Promise((resolve) => (0, child_process_1.execFile)(executable, args, { cwd }, (_error, stdout) => resolve(stdout ?? "")));
    }
    async pin(item, pin) {
        const executable = this.compiler();
        if (executable && item?.kind === "trace") {
            await this.run(executable, (0, traces_1.pinArguments)(item.trace.path, pin), (0, traces_1.projectOf)(item.trace.path));
            await this.refresh();
        }
    }
    async pick(trace) {
        this.picked = trace;
        this.changed.fire(undefined);
        await this.replay();
    }
    unpick() {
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
    saved(document) {
        if (this.picked && document.fileName.startsWith((0, traces_1.projectOf)(this.picked.path) + path.sep)) {
            void this.replay();
        }
    }
    /** Replays the picked trace, showing its values, and marking where it stopped if it did. */
    async replay() {
        const executable = this.compiler();
        const trace = this.picked;
        if (!executable || !trace) {
            return;
        }
        const root = (0, traces_1.projectOf)(trace.path);
        this.output.clear();
        this.output.appendLine(`▶ replaying ${trace.function}, ${(0, traces_1.traceLabel)(trace)}`);
        const dbgRun = this.dbg.beginRun();
        this.replayRun = dbgRun;
        this.stopped = undefined;
        const lines = new tests_1.LineSplitter();
        let functions = [];
        const handle = (line) => {
            const event = (0, tests_1.parseLine)(line);
            if (event?.type === "functions") {
                functions = event.functions;
            }
            // A replay shows its values only while it is the picked trace's latest: unpicking, or a replay since, replaces it.
            if (event?.type !== "test" || this.replayRun !== dbgRun) {
                return;
            }
            this.dbg.add(dbgRun, (0, dbgValues_1.testHits)(root, event.dbg ?? []));
            this.entered.show("trace", (0, entered_1.replayReport)(root, functions, event.entered ?? []));
            this.stopped = (0, traces_1.stoppedAt)(event, root, (file) => file.startsWith(root + path.sep) && fs.existsSync(file));
            // What it printed, with a request's response, then how it ended.
            this.output.append(event.output ?? "");
            this.output.appendLine(event.outcome === "passed" ? "passed" : `${event.outcome}: ${event.failure?.message ?? ""}`);
        };
        await new Promise((resolve) => {
            const process = (0, child_process_1.spawn)(executable, (0, traces_1.replayArguments)(trace.path), { cwd: root, stdio: ["ignore", "pipe", "pipe"] });
            process.stdout?.setEncoding("utf8");
            process.stdout?.on("data", (chunk) => lines.push(chunk).forEach(handle));
            process.stderr?.setEncoding("utf8");
            process.stderr?.on("data", (chunk) => this.output.append(chunk));
            process.on("close", () => {
                lines.end().forEach(handle);
                resolve();
            });
            process.on("error", () => resolve());
        });
        this.renderStopped();
    }
    /** Marks the line a replay stopped at, as a call the trace doesn't have, in each editor showing its file. */
    renderStopped() {
        for (const editor of vscode.window.visibleTextEditors) {
            const stopped = this.stopped;
            if (stopped && editor.document.uri.fsPath === stopped.file && stopped.line - 1 < editor.document.lineCount) {
                const line = editor.document.lineAt(stopped.line - 1);
                editor.setDecorations(this.stoppedMark, [
                    { range: line.range, renderOptions: { after: { contentText: `not in the trace: ${stopped.message}` } } }
                ]);
            }
            else {
                editor.setDecorations(this.stoppedMark, []);
            }
        }
    }
}
exports.TracesView = TracesView;
//# sourceMappingURL=tracesView.js.map