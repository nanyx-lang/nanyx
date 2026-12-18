import * as path from "path";
import { isListed, TestRunEvent } from "./tests";

/**
 * The Traces view's model, apart from VS Code (`tracesView.ts` shows it): the traces a project keeps of its functions'
 * calls, as `nanyx traces list --format json` writes them, grouped by function; the arguments that list, replay, pin and
 * unpin them; and where a replay stopped, at a call its trace doesn't have, from `nanyx traces replay --format json`,
 * which reports as `nanyx test --format json` does (see `tests.ts`).
 */

/** What made a traced call: a test's run, or a request a handler received. */
export type TraceStart = { kind: "test"; name: string } | { kind: "request"; method: string; path: string };

/** A trace a project keeps: its function, by module and def, as written, its file, when it was made, whether it is pinned, and what made it. */
export interface StoredTrace {
  module: string;
  name: string;
  function: string;
  path: string;
  madeAt: string;
  pinned: boolean;
  start: TraceStart;
}

/** A traced function, the root of the project that keeps its traces, and its traces, newest first. */
export interface TracedFunction {
  function: string;
  project: string;
  traces: StoredTrace[];
}

/** One line of `nanyx traces list --format json` as a trace; none for a line that isn't one. */
export function parseTraceLine(line: string): StoredTrace | undefined {
  const trimmed = line.trim();
  if (!trimmed.startsWith("{")) {
    return undefined;
  }
  try {
    const parsed = JSON.parse(trimmed);
    const start = parsed?.start;
    const known =
      (start?.kind === "test" && typeof start.name === "string") ||
      (start?.kind === "request" && typeof start.method === "string" && typeof start.path === "string");
    return typeof parsed?.function === "string" && typeof parsed.path === "string" && typeof parsed.madeAt === "string" && known
      ? {
          module: String(parsed.module ?? ""),
          name: String(parsed.name ?? ""),
          function: parsed.function,
          path: parsed.path,
          madeAt: parsed.madeAt,
          pinned: parsed.pinned === true,
          start: start.kind === "test" ? { kind: "test", name: start.name } : { kind: "request", method: start.method, path: start.path }
        }
      : undefined;
  } catch {
    return undefined;
  }
}

/**
 * The traces of a listing's lines, by function and the project that keeps them, in the order the listing names them,
 * each function's newest first. A trace listed twice, by two listings of one project, is kept once.
 */
export function tracedFunctions(lines: string[]): TracedFunction[] {
  const functions = new Map<string, TracedFunction>();
  const seen = new Set<string>();
  for (const trace of lines.map(parseTraceLine)) {
    if (trace && !seen.has(trace.path)) {
      seen.add(trace.path);
      const project = projectOf(trace.path);
      const key = JSON.stringify([project, trace.function]);
      const traced = functions.get(key) ?? { function: trace.function, project, traces: [] };
      traced.traces.push(trace);
      functions.set(key, traced);
    }
  }
  return [...functions.values()].map((traced) => ({
    ...traced,
    traces: [...traced.traces].sort((a, b) => (a.madeAt < b.madeAt ? 1 : a.madeAt > b.madeAt ? -1 : 0))
  }));
}

/**
 * The roots of the projects that keep the traces at `traces`, each once, in the order first found, leaving out those
 * the Testing view doesn't list, as one under `.claude` or `node_modules` of the workspace's folders (`folders`): a
 * package or a script below a workspace folder keeps its traces in its own directory, not the folder's.
 */
export function traceProjects(traces: string[], folders: string[]): string[] {
  const projects = [...new Set(traces.map(projectOf))];
  return projects.filter((project) => isListed(path.join(project, ".nanyx"), folders));
}

/** The arguments of `nanyx` that list a project's traces, run in its directory. */
export function listArguments(): string[] {
  return ["traces", "list", "--format", "json"];
}

/** The arguments of `nanyx` that replay the trace at `trace` through the code as it is now. */
export function replayArguments(trace: string): string[] {
  return ["traces", "replay", trace, "--format", "json"];
}

/** The arguments of `nanyx` that pin the trace at `trace`, or unpin it. */
export function pinArguments(trace: string, pin: boolean): string[] {
  return ["traces", pin ? "pin" : "unpin", trace];
}

/** What a trace is listed as: what made it, then when, in the local time `local` writes. */
export function traceLabel(trace: StoredTrace, local: (date: Date) => string = (date) => date.toLocaleString()): string {
  const start = trace.start.kind === "test" ? "test run" : `${trace.start.method} ${trace.start.path}`;
  return `${start}, ${local(new Date(trace.madeAt))}`;
}

/** The root of the project whose trace is at `trace`: the directory its `.nanyx` is in. */
export function projectOf(trace: string): string {
  let directory = path.dirname(trace);
  while (path.basename(directory) !== ".nanyx") {
    const parent = path.dirname(directory);
    if (parent === directory) {
      return path.dirname(trace);
    }
    directory = parent;
  }
  return path.dirname(directory);
}

/** Where a replay stopped, at a call its trace doesn't have: the file, a full path, the line, from 1, and why. */
export interface Stopped {
  file: string;
  line: number;
  message: string;
}

/**
 * Where the replay `event` reports stopped, at a call its trace doesn't have: the innermost frame of its stack in a
 * file of the project at `root`, as `inProject` says of the file's full path; none for a replay that didn't.
 */
export function stoppedAt(event: TestRunEvent, root: string, inProject: (file: string) => boolean): Stopped | undefined {
  if (event.failure?.kind !== "diverged") {
    return undefined;
  }
  for (const frame of event.failure.stack ?? []) {
    if (frame.file !== undefined && frame.line !== undefined) {
      const file = path.isAbsolute(frame.file) ? frame.file : path.join(root, frame.file);
      if (inProject(file)) {
        return { file, line: frame.line, message: event.failure.message ?? "a call the trace doesn't have" };
      }
    }
  }
  return undefined;
}
