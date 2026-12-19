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
exports.liveTaskType = void 0;
exports.watchTask = watchTask;
const child_process_1 = require("child_process");
const vscode = __importStar(require("vscode"));
const live_1 = require("./live");
const tests_1 = require("./tests");
/** The type of live mode's tasks, which `package.json` declares. */
exports.liveTaskType = "nanyx-live";
/**
 * The terminal of a live task: it runs `nanyx <args>` in `directory` with no input, shows what it writes, and says
 * when each of its runs starts and ends (see `watchMark`). Closing the terminal, as stopping the task does, or Ctrl+C
 * in it, stops it; once it has ended, the terminal closes, and the task with it.
 */
class WatchTerminal {
    constructor(executable, args, directory, events) {
        this.executable = executable;
        this.args = args;
        this.directory = directory;
        this.events = events;
        this.written = new vscode.EventEmitter();
        this.closed = new vscode.EventEmitter();
        this.onDidWrite = this.written.event;
        this.onDidClose = this.closed.event;
    }
    open() {
        const process = (0, child_process_1.spawn)(this.executable, this.args, { cwd: this.directory, stdio: ["ignore", "pipe", "pipe"] });
        this.process = process;
        const show = (text) => this.written.fire(text.replace(/\r?\n/g, "\r\n"));
        const out = new tests_1.LineSplitter();
        const takeOut = (line) => {
            const shown = this.events.stdoutLine ? this.events.stdoutLine(line) : line;
            if (shown !== undefined) {
                show(`${shown}\n`);
            }
        };
        const err = new tests_1.LineSplitter();
        const takeErr = (line) => {
            const mark = (0, live_1.watchMark)(line);
            if (mark?.ended === false) {
                this.events.started(mark.number);
            }
            this.events.stderrLine?.(line);
            show(`${line}\n`);
            if (mark?.ended) {
                this.events.ended(mark.number);
            }
        };
        process.stdout?.setEncoding("utf8");
        process.stdout?.on("data", (chunk) => (this.events.stdoutLine ? out.push(chunk).forEach(takeOut) : show(chunk)));
        process.stderr?.setEncoding("utf8");
        process.stderr?.on("data", (chunk) => err.push(chunk).forEach(takeErr));
        process.on("error", (error) => show(`Couldn't start nanyx: ${error.message}\n`));
        process.on("close", (code) => {
            out.end().forEach(takeOut);
            err.end().forEach(takeErr);
            this.closed.fire(code ?? 0);
        });
    }
    close() {
        this.process?.kill();
    }
    /** Ctrl+C stops the watch, as it does in a terminal of its own; nothing else typed goes anywhere, since a run has no input. */
    handleInput(data) {
        if (data === "\x03") {
            this.process?.kill();
        }
    }
}
/**
 * A task called `name`, of the workspace, that runs `nanyx <args>` in `directory`, a watch, until it is stopped, in a
 * terminal of its own (see `WatchTerminal`), so that it shows in VS Code's running tasks. `key` tells live mode's
 * tasks apart.
 */
function watchTask(name, key, executable, args, directory, events) {
    const task = new vscode.Task({ type: exports.liveTaskType, key }, vscode.TaskScope.Workspace, name, "nanyx", new vscode.CustomExecution(async () => new WatchTerminal(executable, args, directory, events)));
    task.isBackground = true;
    task.presentationOptions = { reveal: vscode.TaskRevealKind.Never, panel: vscode.TaskPanelKind.Dedicated, clear: true, echo: false };
    return task;
}
//# sourceMappingURL=liveTask.js.map