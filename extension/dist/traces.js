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
exports.parseTraceLine = parseTraceLine;
exports.tracedFunctions = tracedFunctions;
exports.traceProjects = traceProjects;
exports.listArguments = listArguments;
exports.replayArguments = replayArguments;
exports.pinArguments = pinArguments;
exports.traceLabel = traceLabel;
exports.projectOf = projectOf;
exports.stoppedAt = stoppedAt;
const path = __importStar(require("path"));
const tests_1 = require("./tests");
/** One line of `nanyx traces list --format json` as a trace; none for a line that isn't one. */
function parseTraceLine(line) {
    const trimmed = line.trim();
    if (!trimmed.startsWith("{")) {
        return undefined;
    }
    try {
        const parsed = JSON.parse(trimmed);
        const start = parsed?.start;
        const known = (start?.kind === "test" && typeof start.name === "string") ||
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
    }
    catch {
        return undefined;
    }
}
/**
 * The traces of a listing's lines, by function and the project that keeps them, in the order the listing names them,
 * each function's newest first. A trace listed twice, by two listings of one project, is kept once.
 */
function tracedFunctions(lines) {
    const functions = new Map();
    const seen = new Set();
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
function traceProjects(traces, folders) {
    const projects = [...new Set(traces.map(projectOf))];
    return projects.filter((project) => (0, tests_1.isListed)(path.join(project, ".nanyx"), folders));
}
/** The arguments of `nanyx` that list a project's traces, run in its directory. */
function listArguments() {
    return ["traces", "list", "--format", "json"];
}
/** The arguments of `nanyx` that replay the trace at `trace` through the code as it is now. */
function replayArguments(trace) {
    return ["traces", "replay", trace, "--format", "json"];
}
/** The arguments of `nanyx` that pin the trace at `trace`, or unpin it. */
function pinArguments(trace, pin) {
    return ["traces", pin ? "pin" : "unpin", trace];
}
/** What a trace is listed as: what made it, then when, in the local time `local` writes. */
function traceLabel(trace, local = (date) => date.toLocaleString()) {
    const start = trace.start.kind === "test" ? "test run" : `${trace.start.method} ${trace.start.path}`;
    return `${start}, ${local(new Date(trace.madeAt))}`;
}
/** The root of the project whose trace is at `trace`: the directory its `.nanyx` is in. */
function projectOf(trace) {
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
/**
 * Where the replay `event` reports stopped, at a call its trace doesn't have: the innermost frame of its stack in a
 * file of the project at `root`, as `inProject` says of the file's full path; none for a replay that didn't.
 */
function stoppedAt(event, root, inProject) {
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
//# sourceMappingURL=traces.js.map