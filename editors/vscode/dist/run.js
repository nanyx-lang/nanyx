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
exports.deleteDbgChannels = deleteDbgChannels;
exports.watchPackageFiles = watchPackageFiles;
exports.registerEntryLenses = registerEntryLenses;
exports.run = run;
const crypto_1 = require("crypto");
const fs = __importStar(require("fs"));
const os = __importStar(require("os"));
const path = __importStar(require("path"));
const vscode = __importStar(require("vscode"));
const dbgValues_1 = require("./dbgValues");
const live_1 = require("./live");
const runTarget_1 = require("./runTarget");
/** The files runs still going write their `dbg`s to, which are deleted when the run ends or the extension stops. */
const channels = new Set();
/** Deletes the files of the runs still going, as the extension stops. */
function deleteDbgChannels() {
    channels.forEach((file) => fs.rmSync(file, { force: true }));
    channels.clear();
}
/** How often a run's `dbg` file is read for what it has written since. */
const readEvery = 200;
/** The context key listing the visible `.nyx` files that are in a package, whose editors show the button that runs it. */
const contextPackageFiles = "nanyx.packageFiles";
/** Keeps `nanyx.packageFiles` up to date as editors open and close and manifests are made and deleted. */
function watchPackageFiles() {
    const update = () => {
        const files = vscode.window.visibleTextEditors
            .map((editor) => editor.document.uri)
            .filter((uri) => uri.scheme === "file" && uri.fsPath.endsWith(".nyx"))
            .map((uri) => uri.fsPath);
        void vscode.commands.executeCommand("setContext", contextPackageFiles, (0, runTarget_1.filesInPackages)([...new Set(files)]));
    };
    const manifests = vscode.workspace.createFileSystemWatcher("**/*.nyxp", false, true, false);
    update();
    return [manifests, manifests.onDidCreate(update), manifests.onDidDelete(update), vscode.window.onDidChangeVisibleTextEditors(update)];
}
/**
 * Shows **Run** and **Debug** links above the first entry point of a `.nyx` file on disk (see `EntryLens`): **Run** runs its
 * package, or else the file, as the editor title's run buttons do, and **Debug** debugs the same program.
 */
function registerEntryLenses(commands) {
    return vscode.languages.registerCodeLensProvider({ language: "nanyx", scheme: "file" }, {
        provideCodeLenses(document) {
            return (0, runTarget_1.entryLenses)(document.getText(), document.fileName, (0, live_1.packageDirectoryOf)(document.fileName)).flatMap((lens) => {
                const range = new vscode.Range(lens.line, 0, lens.line, 0);
                return [
                    new vscode.CodeLens(range, {
                        title: "$(play) Run",
                        command: lens.runs === "package" ? commands.runPackage : commands.runFile,
                        arguments: [document.uri]
                    }),
                    new vscode.CodeLens(range, { title: "$(debug-alt) Debug", command: commands.debug, arguments: [vscode.Uri.file(lens.debugs)] })
                ];
            });
        }
    });
}
/**
 * Runs a saved `.nyx` file, or a package by its directory, with `nanyx run`, as a task: the program gets a terminal of
 * its own in the panel, so it can read from stdin and be stopped with Ctrl+C, and running it again reuses it.
 * In development mode it runs with `--timings`, so the terminal shows how long each module took to check.
 * Its `dbg`s go to a file of their own (`--dbg-to`), which is read as the program runs, and `dbg` shows their values
 * in the editor, not in the terminal.
 */
async function run(executable, target, dbg) {
    const folder = vscode.workspace.getWorkspaceFolder(vscode.Uri.file(target.target));
    const channel = path.join(os.tmpdir(), `nanyx-dbg-${(0, crypto_1.randomUUID)()}.jsonl`);
    const timings = vscode.workspace.getConfiguration("nanyx").get("developmentMode", false);
    const args = (0, runTarget_1.runArguments)(target, channel, timings);
    const task = new vscode.Task((0, runTarget_1.runTaskDefinition)(target), folder ?? vscode.TaskScope.Global, `run ${target.name}`, "nanyx", 
    // A process, not a shell command line, so a path with spaces or quotes in it needs no escaping.
    new vscode.ProcessExecution(executable, args, { cwd: (0, runTarget_1.runDirectory)(target, folder?.uri.fsPath) }), 
    // No problem matcher: the language server already reports the file's errors in the editor.
    []);
    task.presentationOptions = {
        reveal: vscode.TaskRevealKind.Always,
        panel: vscode.TaskPanelKind.Dedicated,
        clear: true
    };
    channels.add(channel);
    const run = dbg.beginRun();
    const reader = new dbgValues_1.HitReader(channel);
    const read = () => {
        const hits = reader.read();
        if (hits.length > 0) {
            dbg.add(run, hits);
        }
    };
    const reading = setInterval(read, readEvery);
    const execution = await vscode.tasks.executeTask(task);
    const ended = vscode.tasks.onDidEndTaskProcess((event) => {
        if (event.execution === execution) {
            clearInterval(reading);
            ended.dispose();
            read();
            fs.rmSync(channel, { force: true });
            channels.delete(channel);
        }
    });
}
//# sourceMappingURL=run.js.map