import { randomUUID } from "crypto";
import * as fs from "fs";
import * as os from "os";
import * as path from "path";
import * as vscode from "vscode";
import { consoleOf, debugArguments, NanyxLaunch, portIn, refusalIn, resolvedLaunch, workingDirectory } from "./debug";

/** The command that debugs the active Nanyx file. */
export const COMMAND_DEBUG_FILE = "nanyx.debugFile";

/** How long a session waits for `nanyx` in its terminal to say which port it listens on: long enough for a first build. */
const listenWithin = 120_000;

/** The active editor's file, if it is a Nanyx file on disk. */
function activeNanyxFile(): string | undefined {
  const document = vscode.window.activeTextEditor?.document;
  return document && document.languageId === "nanyx" && document.uri.scheme === "file" ? document.fileName : undefined;
}

/**
 * What `nanyx` writes to `file`, once it has: the port it listens on, or why it won't (see `refusalIn`). None if it
 * writes neither within `within` milliseconds, or `ended` says it stopped first. The file is read once more after it
 * stops, since `nanyx` writes why just before it does.
 */
export async function portWritten(file: string, within: number, ended: () => boolean): Promise<{ port: number } | { refused: string } | undefined> {
  const read = () => {
    try {
      const text = fs.readFileSync(file, "utf8");
      const port = portIn(text);
      const refused = refusalIn(text);
      return port !== undefined ? { port } : refused !== undefined ? { refused } : undefined;
    } catch {
      // Not written yet.
      return undefined;
    }
  };
  const until = Date.now() + within;
  while (Date.now() < until && !ended()) {
    const written = read();
    if (written) {
      return written;
    }
    await new Promise((resolve) => setTimeout(resolve, 50));
  }
  return read();
}

/**
 * Says why a debug session didn't start, `why`, in a notification whose **Show Output** button calls `show`, which
 * shows all `nanyx` wrote, and ends the launch without VS Code's own message, which would say only that it failed.
 */
function launchFailed(why: string, show: () => void): never {
  void vscode.window.showErrorMessage(`Nanyx: the debugger didn't start: ${why}`, "Show Output").then((choice) => choice && show());
  throw new vscode.CancellationError();
}

/**
 * Registers the `nanyx` debug type (see `debug.ts`): a launch configuration's program, or the active file when it has
 * none, is debugged by `nanyx run --debug`, run by the `nanyx` that `compiler` gives. By default it runs in a terminal
 * of its own, which the program reads and writes, and the debugger listens on a port of 127.0.0.1 that the session
 * connects to; with `"console": "debugConsole"`, or where there is no terminal, it is run as the debug adapter itself,
 * what the program writes is in the Debug Console and its input is empty. A configuration with a `port` connects to a
 * debugger listening there already, as the Testing view's debug runs start one. **Nanyx: Debug the current file**
 * starts a session for the active file, or debugs its tests, when `debugTests` takes it, as it takes a test file.
 */
export function registerDebugger(compiler: () => string | undefined, debugTests: (file: string) => boolean): vscode.Disposable[] {
  const notes = new Map<string, string>();
  const configurations: vscode.DebugConfigurationProvider = {
    resolveDebugConfiguration(_folder, config) {
      const resolved = resolvedLaunch(config as NanyxLaunch, activeNanyxFile());
      if (!resolved) {
        void vscode.window.showInformationMessage("Nanyx: open a .nyx file to debug, or name one as the launch configuration's program.");
        return undefined;
      }
      return resolved as vscode.DebugConfiguration;
    }
  };
  const adapters: vscode.DebugAdapterDescriptorFactory = {
    async createDebugAdapterDescriptor(session) {
      const listening = (session.configuration as NanyxLaunch).port;
      if (listening !== undefined) {
        return new vscode.DebugAdapterServer(listening, "127.0.0.1");
      }
      const executable = compiler();
      if (!executable) {
        throw new Error("Nanyx: no nanyx compiler was found to debug with. Run Nanyx: Download the compiler, or set nanyx.path.");
      }
      const config = session.configuration as NanyxLaunch;
      const program = config.program!;
      const cwd = workingDirectory(program, config.cwd);
      const where = consoleOf(config, vscode.env.uiKind === vscode.UIKind.Desktop);
      if (where.console === "integratedTerminal") {
        const portFile = path.join(os.tmpdir(), `nanyx-debug-${randomUUID()}.port`);
        const name = `Nanyx: debug ${path.basename(program)}`;
        let terminal: vscode.Terminal | undefined;
        try {
          terminal = vscode.window.createTerminal({ name, shellPath: executable, shellArgs: debugArguments(program, config.args, portFile, config), cwd });
        } catch (error) {
          // A terminal that can't be made is no reason not to debug: the Debug Console has what the program writes.
          notes.set(session.id, `Nanyx: the program couldn't be run in a terminal (${(error as Error).message}), so what it writes is in the Debug Console, and its input is empty.`);
        }
        if (terminal) {
          let ended = false;
          const closing = vscode.window.onDidCloseTerminal((closed) => {
            if (closed === terminal) {
              ended = true;
            }
          });
          terminal.show(true);
          // It has ended once its process has, which leaves the terminal open with why, or once the terminal is closed.
          const written = await portWritten(portFile, listenWithin, () => ended || terminal!.exitStatus !== undefined);
          closing.dispose();
          fs.rmSync(portFile, { force: true });
          if (written === undefined) {
            launchFailed(`the terminal "${name}" says why.`, () => terminal!.show());
          }
          if ("refused" in written) {
            // Why it won't start, as `nanyx` wrote it in place of a port: its first error, or what can't be debugged yet,
            // such as a served program, with what to do instead.
            launchFailed(written.refused, () => terminal!.show());
          }
          return new vscode.DebugAdapterServer(written.port, "127.0.0.1");
        }
      } else if (where.note) {
        notes.set(session.id, where.note);
      }
      return new vscode.DebugAdapterExecutable(executable, debugArguments(program, config.args, undefined, config), { cwd });
    }
  };
  return [
    vscode.debug.registerDebugConfigurationProvider("nanyx", configurations),
    vscode.debug.registerDebugAdapterDescriptorFactory("nanyx", adapters),
    vscode.debug.onDidStartDebugSession((session) => {
      const note = notes.get(session.id);
      if (note) {
        notes.delete(session.id);
        vscode.debug.activeDebugConsole.appendLine(note);
      }
    }),
    vscode.commands.registerCommand(COMMAND_DEBUG_FILE, async (uri?: vscode.Uri) => {
      const file = uri?.fsPath ?? activeNanyxFile();
      if (!file) {
        void vscode.window.showInformationMessage("Nanyx: open a .nyx file to debug.");
        return;
      }
      if (debugTests(file)) {
        return;
      }
      await vscode.debug.startDebugging(vscode.workspace.getWorkspaceFolder(vscode.Uri.file(file)), {
        type: "nanyx",
        request: "launch",
        name: `Debug ${path.basename(file)}`,
        program: file
      });
    })
  ];
}
