import { ChildProcess, spawn } from "child_process";
import * as vscode from "vscode";
import { watchMark } from "./live";
import { LineSplitter } from "./tests";

/** The type of live mode's tasks, which `package.json` declares. */
export const liveTaskType = "nanyx-live";

/** What a live task tells live mode as its watch runs. */
export interface WatchEvents {
  /** Run `number` has started. */
  started(number: number): void;
  /** Run `number` has ended, or was stopped. */
  ended(number: number): void;
  /**
   * A line the watch wrote to stdout, and what the terminal shows of it: none to show nothing. Without it, stdout is
   * shown as it is written, a line or not.
   */
  stdoutLine?(line: string): string | undefined;
  /** A line the watch wrote to stderr, which the terminal shows as it is. */
  stderrLine?(line: string): void;
}

/**
 * The terminal of a live task: it runs `nanyx <args>` in `directory` with no input, shows what it writes, and says
 * when each of its runs starts and ends (see `watchMark`). Closing the terminal, as stopping the task does, or Ctrl+C
 * in it, stops it; once it has ended, the terminal closes, and the task with it.
 */
class WatchTerminal implements vscode.Pseudoterminal {
  private readonly written = new vscode.EventEmitter<string>();
  private readonly closed = new vscode.EventEmitter<number>();
  readonly onDidWrite = this.written.event;
  readonly onDidClose = this.closed.event;
  private process: ChildProcess | undefined;

  constructor(
    private readonly executable: string,
    private readonly args: string[],
    private readonly directory: string,
    private readonly events: WatchEvents
  ) {}

  open(): void {
    const process = spawn(this.executable, this.args, { cwd: this.directory, stdio: ["ignore", "pipe", "pipe"] });
    this.process = process;
    const show = (text: string) => this.written.fire(text.replace(/\r?\n/g, "\r\n"));
    const out = new LineSplitter();
    const takeOut = (line: string) => {
      const shown = this.events.stdoutLine ? this.events.stdoutLine(line) : line;
      if (shown !== undefined) {
        show(`${shown}\n`);
      }
    };
    const err = new LineSplitter();
    const takeErr = (line: string) => {
      const mark = watchMark(line);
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
    process.stdout?.on("data", (chunk: string) => (this.events.stdoutLine ? out.push(chunk).forEach(takeOut) : show(chunk)));
    process.stderr?.setEncoding("utf8");
    process.stderr?.on("data", (chunk: string) => err.push(chunk).forEach(takeErr));
    process.on("error", (error) => show(`Couldn't start nanyx: ${error.message}\n`));
    process.on("close", (code) => {
      out.end().forEach(takeOut);
      err.end().forEach(takeErr);
      this.closed.fire(code ?? 0);
    });
  }

  close(): void {
    this.process?.kill();
  }

  /** Ctrl+C stops the watch, as it does in a terminal of its own; nothing else typed goes anywhere, since a run has no input. */
  handleInput(data: string): void {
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
export function watchTask(name: string, key: string, executable: string, args: string[], directory: string, events: WatchEvents): vscode.Task {
  const task = new vscode.Task(
    { type: liveTaskType, key },
    vscode.TaskScope.Workspace,
    name,
    "nanyx",
    new vscode.CustomExecution(async () => new WatchTerminal(executable, args, directory, events))
  );
  task.isBackground = true;
  task.presentationOptions = { reveal: vscode.TaskRevealKind.Never, panel: vscode.TaskPanelKind.Dedicated, clear: true, echo: false };
  return task;
}
