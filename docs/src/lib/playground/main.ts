// The playground page: loads the compiler built for the browser from `/playground/compiler/` as the page opens,
// compiles a hello world at once so that the first Run is quick, and runs programs under the playground host, `nanyx.playground.host`,
// with its runner, in a web worker. A program is one file or a package of several (`files.ts`), each file a state of the
// one editor, listed in the file tree (`tree.ts`) when there are several. What the page holds and how it starts is on
// the Playground page in Deep dives.

import type { EditorState } from "@codemirror/state";
import type { EditorView } from "@codemirror/view";
import { PlaygroundUnavailable, compileAndRun, loadPlayground, releaseNotesUrl, type EditorDiagnostic, type Playground, type Running } from "./compiler";
import { createEditor, enableChecks, setReadOnly, showState, stateFor } from "./editor";
import { asPackage, isManifest, ordered, scriptName, whyNotAPath, type ProgramFile } from "./files";
import { filesOf, shareLink } from "./share";
import { Terminal } from "./terminal";
import { FileTree } from "./tree";

interface Example {
  id: string;
  title: string;
  files: ProgramFile[];
  /** Why the playground can't run it, for an example it shows read-only. */
  readOnly?: string;
}

interface PageData {
  groups: { page: string; title: string; examples: Example[] }[];
  defaultExample: Example;
}

const storageKey = "nanyx.playground.files";
const splitKey = "nanyx.playground.split";

const stored = {
  get(key: string) {
    try {
      return localStorage.getItem(key);
    } catch {
      return null;
    }
  },
  set(key: string, value: string) {
    try {
      localStorage.setItem(key, value);
    } catch {
      // Storage may be turned off; the page works without it.
    }
  },
};

const element = <T extends HTMLElement>(selector: string) => document.querySelector<T>(selector)!;

const data: PageData = JSON.parse(element("#playground-data").textContent!);
const runButton = element<HTMLButtonElement>("[data-run]");
const stopButton = element<HTMLButtonElement>("[data-stop]");
const shareButton = element<HTMLButtonElement>("[data-share]");
const addFileButton = element<HTMLButtonElement>("[data-add-file]");
const examples = element<HTMLSelectElement>("[data-examples]");
const status = element("[data-status]");
const release = element("[data-release]");
const readOnlyNote = element("[data-read-only]");
const watButton = element<HTMLButtonElement>("[data-wat]");
const watPane = element("[data-wat-pane]");
const outputView = element("[data-output]");
const outputTitle = element("[data-output-title]");

let playground: Playground | null = null;
let running: Running | null = null;
/** The program last opened from an example or a link, unchanged, as `JSON.stringify` writes it: replacing it needs no asking. */
let opened: string | null = null;
/** Why the program in the editor can't run, while it is an example the playground shows read-only. */
let readOnly: string | null = null;

/** The program's files, in the tree's order, each an editor state; and the one the editor shows. */
let states = new Map<string, EditorState>();
let current = scriptName;
/** The files the last check found errors in. */
let withErrors = new Set<string>();

const terminal = new Terminal(element("[data-output]"), {
  onLine: (line) => running?.input(line),
  onEnd: () => running?.closeInput(),
  onFile: (path) => {
    if (states.has(path)) showFile(path);
  },
});

let saveTimer: ReturnType<typeof setTimeout> | undefined;
let watTimer: ReturnType<typeof setTimeout> | undefined;
const editor: EditorView = createEditor(element("[data-editor]"), "", {
  onRun: () => void runProgram(),
  onChange: () => {
    clearTimeout(saveTimer);
    saveTimer = setTimeout(save, 300);
    if (watShown) {
      clearTimeout(watTimer);
      watTimer = setTimeout(() => void showWat(), 500);
    }
  },
});

const tree = new FileTree(element("[data-files]"), {
  open: (path) => showFile(path),
  rename: (path) => renameFile(path),
  remove: (path) => removeFile(path),
});

/** The program's files as they are now, the one the editor shows as it has it. */
function program(): ProgramFile[] {
  states.set(current, editor.state);
  return [...states].map(([path, state]) => ({ path, text: state.doc.toString() }));
}

/** Keeps the program as it is now as the one last written, unless it is a read-only example. */
function save() {
  if (readOnly === null) stored.set(storageKey, JSON.stringify(program().map((file) => [file.path, file.text])));
}

/** Shows the file tree as the program and the last check have it. */
function showTree() {
  tree.render([...states.keys()], current, withErrors, readOnly !== null);
}

/** Shows the file `path` in the editor, as it was left. */
function showFile(path: string) {
  states.set(current, editor.state);
  current = path;
  showState(editor, states.get(path)!);
  showTree();
  editor.focus();
}

/** Makes `files` the program, in the tree's order, and shows `show`, or its first source file. */
function setProgram(files: ProgramFile[], show?: string) {
  const sorted = ordered(files);
  states = new Map(sorted.map((file) => [file.path, stateFor(editor, file.text)]));
  current = show && states.has(show) ? show : (sorted.find((file) => file.path === "src/main.nyx") ?? sorted.find((file) => !isManifest(file.path)) ?? sorted[0]).path;
  withErrors = new Set();
  showState(editor, states.get(current)!);
  showTree();
}

/** Whether the WebAssembly text pane is shown in the output's place. */
let watShown = false;

/** Shows the WebAssembly text the program compiles to, or why there is none, if the program hasn't changed since. */
async function showWat() {
  if (!playground) return;
  const files = program();
  const compiled = await playground.compiler.compile(files);
  if (!watShown || JSON.stringify(program()) !== JSON.stringify(files)) return;
  watPane.textContent = compiled.wat ?? ["The code doesn't compile, so it has no WebAssembly text:", ...compiled.diagnostics].join("\n");
}

/** Shows the WebAssembly text pane in the output's place, or the output again. */
function setWatShown(shown: boolean) {
  watShown = shown;
  watButton.setAttribute("aria-pressed", String(shown));
  watPane.hidden = !shown;
  outputView.hidden = shown;
  outputTitle.textContent = shown ? "WebAssembly text" : "Output";
  if (shown) void showWat();
}

const isEdited = () => {
  const files = program();
  return JSON.stringify(files) !== opened && files.some((file) => file.text.trim() !== "");
};

/**
 * Opens `files` in the editor, as a program that can be replaced without asking; read-only, with Run's place taken by
 * `why` it can't run, for an example the playground can't run. Such an example isn't kept as the program last written.
 */
function open(files: ProgramFile[], why: string | null = null) {
  setReadOnlyProgram(why);
  setProgram(files);
  opened = JSON.stringify(program());
  save();
}

/** Shows the editor's program as an example the playground can't run, and why, or as one it runs when `why` is null. */
function setReadOnlyProgram(why: string | null) {
  readOnly = why;
  setReadOnly(editor, why !== null);
  readOnlyNote.textContent = why ?? "";
  readOnlyNote.hidden = why === null;
  addFileButton.disabled = why !== null;
  setRunning(running !== null);
  showTree();
}

function setStatus(text: string) {
  status.textContent = text;
  status.hidden = text === "";
}

/** Shows Run, or Stop in its place while a program runs; Run is enabled once the compiler is ready. */
function setRunning(isRunning: boolean) {
  runButton.hidden = isRunning || readOnly !== null;
  stopButton.hidden = !isRunning;
  runButton.disabled = playground === null;
}

async function runProgram() {
  if (!playground || running || readOnly !== null) return;
  runButton.disabled = true;
  await compileAndRun(playground, terminal, program(), {
    onCompiling: () => setStatus("Compiling…"),
    onStarted: (started) => {
      running = started;
      setStatus("");
      setRunning(true);
    },
  });
  running = null;
  setStatus("");
  setRunning(false);
}

/**
 * Adds a file to the program, asking for its path. A program of one file becomes a package with it (`asPackage`), once
 * it is asked whether to; cancelling the path leaves it as it was.
 */
function addFile() {
  if (readOnly !== null) return;
  let files = program();
  if (files.length === 1) {
    if (!confirm("A program of several files is a package: the playground adds a manifest, playground.nyxp, and moves your code to src/main.nyx, its @entry. Go on?")) return;
    files = asPackage(files[0].text);
  }
  const path = askPath("The new file's path, under src:", "src/", files);
  if (path === null) return;
  const name = path.split("/").pop()!.replace(/\.nyx$/, "");
  setProgram([...files, { path, text: `module ${/^\w+$/.test(name) ? name : "main"}\n\n` }], path);
  save();
  editor.focus();
}

/** Asks for a file's path until it is one `files` can have (`whyNotAPath`), starting from `suggested`; null when cancelled. */
function askPath(question: string, suggested: string, files: ProgramFile[]): string | null {
  let message = question;
  for (;;) {
    const answer = prompt(message, suggested);
    if (answer === null) return null;
    const path = answer.trim();
    const why = whyNotAPath(path, files);
    if (why === null) return path;
    message = `${why}\n${question}`;
    suggested = path;
  }
}

function renameFile(path: string) {
  const files = program();
  const others = files.filter((file) => file.path !== path);
  const renamed = askPath(`Rename ${path} to:`, path, others);
  if (renamed === null || renamed === path) return;
  setProgram(files.map((file) => (file.path === path ? { ...file, path: renamed } : file)), renamed);
  save();
}

function removeFile(path: string) {
  if (!confirm(`Delete ${path}?`)) return;
  setProgram(program().filter((file) => file.path !== path));
  save();
}

/** Opens the program of a share link, if `hash` is one, asking first when the editor's program has changed. */
async function openLink(hash: string, { atLoad }: { atLoad: boolean }) {
  const linked = await filesOf(hash);
  if (linked === null) return false;
  history.replaceState(null, "", location.pathname + location.search);
  if (!Array.isArray(linked)) {
    if (atLoad) open(data.defaultExample.files);
    terminal.notice(`The link's code couldn't be read${atLoad ? ", so the playground opened hello world instead" : ""}.`, "note");
    return true;
  }
  if (!atLoad && isEdited() && !confirm("Replace your code with the code from the link?")) return true;
  open(linked, readOnlyExample(linked));
  terminal.notice("Opened the code from a link. Press Run to run it.", "note");
  return true;
}

/**
 * Why the playground shows `files` read-only, when they are an example it shows so, as the build writes the links that
 * open one in the Examples section: the program it can't run, opened read-only wherever it was opened from.
 */
function readOnlyExample(files: ProgramFile[]): string | null {
  const key = JSON.stringify(ordered(files));
  for (const group of data.groups) {
    for (const example of group.examples) {
      if (example.readOnly && JSON.stringify(ordered(example.files)) === key) return example.readOnly;
    }
  }
  return null;
}

/** The program last written here, if one was kept and reads. */
function lastWritten(): ProgramFile[] | null {
  try {
    const pairs = JSON.parse(stored.get(storageKey) ?? "null");
    if (!Array.isArray(pairs) || pairs.length === 0) return null;
    const files = pairs.map(([path, text]: [string, string]) => ({ path: String(path), text: String(text) }));
    return files.some((file) => file.text.trim() !== "") ? files : null;
  } catch {
    return null;
  }
}

/** What the editor starts with: a share link's program, else what was last written here, else hello world. */
async function startingProgram() {
  if (await openLink(location.hash, { atLoad: true })) return;
  const last = lastWritten();
  if (last !== null) {
    setProgram(last);
    opened = JSON.stringify(program()) === JSON.stringify(ordered(data.defaultExample.files)) ? JSON.stringify(program()) : null;
  } else {
    open(data.defaultExample.files);
  }
}

function wireExamples() {
  const byId = new Map(data.groups.flatMap((group) => group.examples.map((example) => [example.id, example] as const)));
  examples.addEventListener("change", () => {
    const example = byId.get(examples.value);
    examples.value = "";
    if (!example) return;
    if (isEdited() && !confirm(`Replace your code with the example “${example.title}”?`)) return;
    open(example.files, example.readOnly ?? null);
    editor.focus();
  });
}

function wireShare() {
  shareButton.addEventListener("click", async () => {
    const link = await shareLink(program());
    shareButton.dataset.link = link;
    try {
      await navigator.clipboard.writeText(link);
      shareButton.textContent = "Link copied";
    } catch {
      window.prompt("Copy this link to share the code:", link);
    }
    setTimeout(() => (shareButton.textContent = "Share"), 2000);
  });
}

/** The divider between the editor and the output: dragged, or moved with the arrow keys, it resizes them. */
function wireDivider() {
  const split = element("[data-split]");
  const divider = element("[data-divider]");
  const stacked = () => getComputedStyle(split).getPropertyValue("--stacked").trim() === "1";
  const setSplit = (percent: number) => {
    const clamped = Math.min(85, Math.max(15, percent));
    split.style.setProperty("--split", `${clamped}%`);
    divider.setAttribute("aria-valuenow", String(Math.round(clamped)));
    stored.set(splitKey, String(clamped));
  };
  const saved = Number(stored.get(splitKey));
  if (saved) setSplit(saved);
  divider.addEventListener("pointerdown", (event) => {
    event.preventDefault();
    divider.setPointerCapture(event.pointerId);
    const move = (moved: PointerEvent) => {
      const box = split.getBoundingClientRect();
      setSplit(stacked() ? ((moved.clientY - box.top) / box.height) * 100 : ((moved.clientX - box.left) / box.width) * 100);
    };
    const up = () => {
      divider.removeEventListener("pointermove", move);
      divider.removeEventListener("pointerup", up);
    };
    divider.addEventListener("pointermove", move);
    divider.addEventListener("pointerup", up);
  });
  divider.addEventListener("keydown", (event) => {
    const current = Number(divider.getAttribute("aria-valuenow")) || 60;
    const step = { ArrowLeft: -2, ArrowUp: -2, ArrowRight: 2, ArrowDown: 2 }[event.key];
    if (step === undefined) return;
    event.preventDefault();
    setSplit(current + step);
  });
}

/** The compiler release the page runs, linked to its notes. */
function showRelease(name: string | null) {
  if (name) {
    const link = document.createElement("a");
    link.href = releaseNotesUrl(name);
    link.target = "_blank";
    link.rel = "noopener";
    link.textContent = `Nanyx ${name}`;
    release.replaceChildren(link);
  } else {
    release.textContent = "Nanyx, built locally";
  }
}

/**
 * Checks the program, for the editor whose text is `code`: marks the files the check finds errors in, and gives the
 * diagnostics of the one the editor shows, for it to underline. A check asked for a text the editor no longer shows, or
 * that ends after the program changed, gives nothing, so that its places never land on another text.
 */
async function checkProgram(check: (files: ProgramFile[]) => Promise<EditorDiagnostic[]>, code: string) {
  const shown = current;
  const files = program();
  if (files.find((file) => file.path === shown)?.text !== code) return [];
  const found = await check(files);
  // A check of a program since replaced, or of another file than the one now shown, is stale: its places are another
  // text's.
  const now = program();
  if (now.length !== files.length || now.some((file, index) => file.path !== files[index].path || file.text !== files[index].text)) return [];
  withErrors = new Set(found.filter((diagnostic) => diagnostic.error && diagnostic.file).map((diagnostic) => diagnostic.file!));
  showTree();
  return found.filter((diagnostic) => (diagnostic.file ?? shown) === shown);
}

async function loadCompiler() {
  try {
    playground = await loadPlayground(data.defaultExample.files[0].text);
  } catch (error) {
    setStatus("");
    terminal.notice(error instanceof PlaygroundUnavailable ? error.message : `The compiler didn't load: ${error}`, "diagnostic");
    return;
  }
  showRelease(playground.release);
  // A compiler that can check code as it is typed can show its WebAssembly text too; one released before it can't.
  const check = playground.compiler.check;
  if (check) {
    enableChecks(editor, (code) => checkProgram(check, code));
    watButton.hidden = false;
  }
  if (!playground.runner.canReadInput) {
    terminal.notice("This page isn't cross-origin isolated, so programs can't read input. Reload it to fix that.", "note");
  }
  setStatus("");
  setRunning(false);
  document.documentElement.dataset.playground = "ready";
}

runButton.addEventListener("click", () => void runProgram());
watButton.addEventListener("click", () => setWatShown(!watShown));
stopButton.addEventListener("click", () => running?.stop());
addFileButton.addEventListener("click", () => addFile());
element("[data-clear]").addEventListener("click", () => terminal.clear());
// Ctrl+Enter runs from anywhere on the page but the input line, where Enter gives the line. The editor handles its own.
document.addEventListener("keydown", (event) => {
  if (event.defaultPrevented) return;
  if (event.key === "Enter" && (event.ctrlKey || event.metaKey) && !(event.target instanceof HTMLInputElement)) {
    event.preventDefault();
    void runProgram();
  }
});
addEventListener("hashchange", () => void openLink(location.hash, { atLoad: false }));
wireExamples();
wireShare();
wireDivider();
await startingProgram();
void loadCompiler();
