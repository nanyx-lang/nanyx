// A playground program's files: one script, `main.nyx`, or a package, its manifest at the top and its sources under
// `src/`, as the compiler built for the browser takes them (`BrowserCompiler.CompileFiles`). The page keeps them in this
// order, which is the tree's and a share link's.

/** A file of a program: its path, relative and by `/`, and its text. */
export interface ProgramFile {
  path: string;
  text: string;
}

/** The name a program of one file has. */
export const scriptName = "main.nyx";

/** Whether `path` is a package's manifest: a `.nyxp` file at the top. */
export const isManifest = (path: string) => !path.includes("/") && path.endsWith(".nyxp");

/** A program of one file, `main.nyx`, whose text is `code`. */
export const script = (code: string): ProgramFile[] => [{ path: scriptName, text: code }];

/** `files` in the tree's order: the manifest first, then each folder's files before its folders', by name. */
export function ordered(files: ProgramFile[]): ProgramFile[] {
  const key = (path: string) => {
    const parts = path.split("/");
    // A file sorts before a folder beside it: its last part is marked as a file's.
    return [...parts.slice(0, -1).map((part) => "1" + part), "0" + parts[parts.length - 1]];
  };
  const compare = (a: string, b: string) => {
    if (isManifest(a) !== isManifest(b)) return isManifest(a) ? -1 : 1;
    const [x, y] = [key(a), key(b)];
    for (let i = 0; i < Math.min(x.length, y.length); i++) {
      if (x[i] !== y[i]) return x[i] < y[i] ? -1 : 1;
    }
    return x.length - y.length;
  };
  return [...files].sort((a, b) => compare(a.path, b.path));
}

/**
 * Why `path` can't be a new file's of `files`, or null when it can: it must be a relative path inside the program, by
 * `/`, of a `.nyx` file, and not one the program has.
 */
export function whyNotAPath(path: string, files: ProgramFile[]): string | null {
  if (path === "") return "A file needs a name.";
  if (path.startsWith("/") || path.includes("\\") || path.includes(":") || path.split("/").some((part) => part === "" || part === "." || part === ".."))
    return `“${path}” isn't a path inside the program, such as src/shapes.nyx.`;
  if (!path.endsWith(".nyx")) return "A program's files are Nanyx source files, whose names end in .nyx.";
  if (files.some((file) => file.path === path)) return `The program has a file ${path} already.`;
  return null;
}

/** The manifest a script becomes a package with: `playground`, its sources under `src/`, linting with `linters`. */
function manifestText(linters: string[]) {
  const lines = [
    "-- A package: its manifest, and its source files under src. Its @entry runs when you press Run.",
    'package = (name = "playground", version = "0.1.0", sources = ["src/**/*.nyx"])',
    'host = (package = "nanyx.playground.host")',
  ];
  if (linters.length > 0) lines.push(`linters = [${linters.map((linter) => `(package = "${linter}")`).join(", ")}]`);
  return lines.join("\n") + "\n";
}

/** A line that starts a declaration, which stays where it is when a script becomes a package's `src/main.nyx`. */
const declaration = /^(@\w+|(export\s+)?(def|type|context|pattern|import|module)\b|--)/;

/**
 * The program `code`, a script, becomes as a package, so that files can be added to it: a manifest, `playground.nyxp`,
 * and the script as `src/main.nyx`, a module named `main`, as a package's source file must be. Its declarations stay
 * where they are, and its statements, which a package's module can't have at the top, become its `@entry`, in their
 * order; a script that has an `@entry` keeps it. A `::linter` line becomes the manifest's, and the script's other
 * directives are left, for the compiler to say where they go.
 */
export function asPackage(code: string): ProgramFile[] {
  const lines = code.replace(/\r\n/g, "\n").split("\n");
  const linters: string[] = [];
  const kept: string[] = [];
  const statements: string[] = [];
  const hasEntry = lines.some((line) => /^@entry\b/.test(line));
  let inStatement = false;
  for (const line of lines) {
    const linter = /^::linter\s+(\S+)\s*$/.exec(line);
    if (linter) {
      linters.push(linter[1]);
      continue;
    }
    // A line at the start that isn't a declaration starts a statement; an indented line, or one that closes a bracket
    // or goes on a match, belongs to what is above it.
    const startsSomething = line !== "" && !/^[\s)\]}|]/.test(line);
    if (startsSomething) inStatement = !hasEntry && !declaration.test(line) && !line.startsWith("::");
    if (inStatement) statements.push(line);
    else kept.push(line);
  }
  const body = kept.join("\n").replace(/^\n+/, "").replace(/\n+$/, "");
  const hasModule = /^module\s+\w/m.test(body);
  const entry =
    statements.length > 0
      ? "@entry\ndef main = {\n" + statements.map((line) => (line === "" ? "" : "  " + line)).join("\n").replace(/\n+$/, "") + "\n}\n"
      : "";
  const main = [hasModule ? "" : "module main", body, entry].filter((part) => part !== "").join("\n\n");
  return [
    { path: "playground.nyxp", text: manifestText(linters) },
    { path: "src/main.nyx", text: main.endsWith("\n") ? main : main + "\n" },
  ];
}
