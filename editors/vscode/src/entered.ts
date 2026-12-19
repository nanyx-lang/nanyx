import * as path from "path";

/**
 * The functions a run entered, apart from VS Code (`enteredView.ts` fades the rest): a run that shows every value, a
 * trace's replay or live mode's, lists each function of the project's own files it may enter before it runs, and reports
 * each it enters, the first time, where it starts. A function it lists and didn't enter never ran, though a function
 * that ran may have shown no value, so the editor fades it. A replay reports them in `nanyx traces replay --format json`,
 * its `functions` event and its test's `entered`; `nanyx run --show-values --dbg-to` on its channel, as lines of the
 * kinds `function` and `entered`.
 */

/**
 * A function a run may enter: its file, a full path, where it starts and ends, from 1, the end just after its last
 * character, and the name of the def it is the value of, if it is one.
 */
export interface ListedFunction {
  file: string;
  line: number;
  column: number;
  endLine: number;
  endColumn: number;
  name?: string;
}

/** Where a function a run entered starts: its file, a full path, and its line and column, from 1. */
export interface EnteredFunction {
  file: string;
  line: number;
  column: number;
}

/** What a run reports of the functions it may enter and those it entered. */
export interface EnteredReport {
  functions: ListedFunction[];
  entered: EnteredFunction[];
}

/** A range to fade, counted from 0, its end just after its last character. */
export interface FadedRange {
  startLine: number;
  startCharacter: number;
  endLine: number;
  endCharacter: number;
}

/** A line of a run's channel that lists a function or says one was entered; none for any other line. */
export type ChannelLine = { kind: "function"; function: ListedFunction } | { kind: "entered"; entered: EnteredFunction };

/** One line of `nanyx run --dbg-to` as a function it lists or one it entered; none for a line that is neither. */
export function parseChannelLine(line: string): ChannelLine | undefined {
  const trimmed = line.trim();
  if (!trimmed.startsWith("{")) {
    return undefined;
  }
  try {
    const parsed = JSON.parse(trimmed);
    const place = typeof parsed?.file === "string" && typeof parsed.line === "number" && typeof parsed.column === "number";
    if (place && parsed.kind === "function" && typeof parsed.endLine === "number" && typeof parsed.endColumn === "number") {
      return { kind: "function", function: listedOf(parsed, parsed.file) };
    }
    return place && parsed.kind === "entered" ? { kind: "entered", entered: { file: parsed.file, line: parsed.line, column: parsed.column } } : undefined;
  } catch {
    return undefined;
  }
}

/** `written` as a listed function, in the file `file`. */
function listedOf(written: { line: number; column: number; endLine: number; endColumn: number; name?: unknown }, file: string): ListedFunction {
  const listed: ListedFunction = { file, line: written.line, column: written.column, endLine: written.endLine, endColumn: written.endColumn };
  return typeof written.name === "string" ? { ...listed, name: written.name } : listed;
}

/** The full path of `file`, as a replay names it: from `root`, the package's directory or the script's. */
function fromRoot(root: string, file: string): string {
  return path.isAbsolute(file) ? file : path.join(root, file);
}

/**
 * What a replay reports, from `nanyx traces replay --format json`: the functions its `functions` event lists and those its
 * test entered, each file named from `root`.
 */
export function replayReport(
  root: string,
  functions: { file: string; line: number; column: number; endLine: number; endColumn: number; name?: string }[],
  entered: { file: string; line: number; column: number }[]
): EnteredReport {
  return {
    functions: functions.map((listed) => listedOf(listed, fromRoot(root, listed.file))),
    entered: entered.map((place) => ({ ...place, file: fromRoot(root, place.file) }))
  };
}

/** The key of where a function starts. */
const startOf = (place: { file: string; line: number; column: number }) => `${place.file}:${place.line}:${place.column}`;

/** Whether `inner` is within `outer`, both of one file. */
function within(inner: ListedFunction, outer: ListedFunction): boolean {
  const before = (line: number, column: number, otherLine: number, otherColumn: number) => line < otherLine || (line === otherLine && column <= otherColumn);
  return before(outer.line, outer.column, inner.line, inner.column) && before(inner.endLine, inner.endColumn, outer.endLine, outer.endColumn);
}

/**
 * The ranges to fade in each file `report` covers, by file: each function it lists that it didn't enter, but for one
 * within another it didn't enter, which fades with it. A def's function fades from the start of the def's line, which
 * `lineText` gives (by the file and the line, from 1), so that `def name =` fades with it; any other, a lambda, from where
 * it starts. Two functions listed at one place, a copy the compiler made of one, are entered if either is.
 */
export function fadedRanges(report: EnteredReport, lineText: (file: string, line: number) => string | undefined): Map<string, FadedRange[]> {
  const entered = new Set(report.entered.map(startOf));
  const unentered = report.functions.filter((listed) => !entered.has(startOf(listed)));
  const outermost = unentered.filter((listed) => !unentered.some((other) => other !== listed && other.file === listed.file && startOf(other) !== startOf(listed) && within(listed, other)));
  const ranges = new Map<string, FadedRange[]>();
  for (const listed of outermost) {
    const text = listed.name !== undefined ? lineText(listed.file, listed.line) : undefined;
    const indent = text === undefined ? listed.column - 1 : text.length - text.trimStart().length;
    const range = { startLine: listed.line - 1, startCharacter: Math.min(indent, listed.column - 1), endLine: listed.endLine - 1, endCharacter: listed.endColumn - 1 };
    const known = ranges.get(listed.file) ?? [];
    if (!known.some((other) => other.startLine === range.startLine && other.startCharacter === range.startCharacter)) {
      ranges.set(listed.file, [...known, range]);
    }
  }
  ranges.forEach((fileRanges) => fileRanges.sort((a, b) => a.startLine - b.startLine || a.startCharacter - b.startCharacter));
  return ranges;
}
