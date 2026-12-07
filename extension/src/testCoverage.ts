import { CoverageEvent, PointsEvent, positionOf, TestRunEvent } from "./tests";

/**
 * Test coverage, apart from VS Code: what `nanyx test --coverage --format json` says each test ran, kept across runs,
 * and how each line of a file is marked from it (`coverageView.ts` draws the marks, and `testController.ts` gives VS
 * Code's own coverage view the statements). A run's `points` event lists each place of the project's own files a test
 * may run, a coverage point, and each `test` event the points it ran, `covered`, by their numbers in their file's list,
 * and where a test that failed failed, `failedAt`.
 *
 * A line is marked by the innermost points whose spans hold it: those holding it that hold no other point that holds
 * it, such as the arm of a `match` on that line rather than the `match`. It is `failed` when a failing test ran one
 * of them, `passed` when only passing tests ran them, and `notRun` when no test ran any. A line no point holds, such
 * as a comment or a type declaration, isn't marked.
 */

/** Where a coverage point is, in a file: its first and last lines and characters, from 0, the end just after it. */
export interface PointRange {
  startLine: number;
  startCharacter: number;
  endLine: number;
  endCharacter: number;
}

/** How a line is marked. */
export type LineState = "passed" | "failed" | "notRun";

/** Where a test failed, from 0, and what it said. */
export interface FailedAt {
  line: number;
  character: number;
  message: string;
}

/** What a test's last run that recorded coverage ran. */
interface CoveredTest {
  label: string;
  passed: boolean;
  /** The numbers of the points it ran, by each file's full path. */
  covered: Map<string, Set<number>>;
  /** Where it failed, by the file's full path. */
  failedAt?: { file: string } & FailedAt;
}

/** A file's points, as the last run that reported them listed them. */
interface FilePoints {
  /** The points written as the run wrote them, which tells a build whose points are the same from one whose aren't. */
  key: string;
  points: PointRange[];
}

/** One of a file's statements for VS Code's coverage view: its range, and whether a test ran it. */
export interface Statement {
  range: PointRange;
  executed: boolean;
}

/** A test that failed at a line, for the mark there. */
export interface Failure extends FailedAt {
  test: string;
}

/** What a file's lines are marked with: each marked line's state, by its number from 0, and the failures in it. */
export interface FileMarks {
  lines: Map<number, LineState>;
  failures: Failure[];
}

/** An edit of a file, as VS Code gives it: the lines, from 0, of the text it replaced, and the text it put there. */
export interface LineChange {
  startLine: number;
  endLine: number;
  text: string;
}

/**
 * Where line `line`, from 0, is once `changes`, an edit's changes, each given where the text was before the edit, are
 * made: moved by the lines added and taken away above it, and none for a line the edit replaced, but for the line it
 * starts on, which is still there.
 */
export function shiftedLine(line: number, changes: readonly LineChange[]): number | undefined {
  let moved: number | undefined = line;
  // From the last change to the first, so that each change is where it was when the ones above it are made.
  for (const change of [...changes].sort((a, b) => b.startLine - a.startLine)) {
    if (moved === undefined || moved < change.startLine) {
      continue;
    }
    const added = change.text.split("\n").length - 1;
    if (moved > change.endLine) {
      moved += added - (change.endLine - change.startLine);
    } else if (moved > change.startLine) {
      moved = undefined;
    }
  }
  return moved;
}

/** `marks` once `changes`, an edit's, are made: each mark on its line as it moves, and those on lines replaced gone. */
export function shiftedMarks(marks: FileMarks, changes: readonly LineChange[]): FileMarks {
  const lines = new Map<number, LineState>();
  for (const [line, state] of marks.lines) {
    const moved = shiftedLine(line, changes);
    if (moved !== undefined) {
      lines.set(moved, state);
    }
  }
  const failures = marks.failures.flatMap((failure) => {
    const moved = shiftedLine(failure.line, changes);
    return moved === undefined ? [] : [{ ...failure, line: moved }];
  });
  return { lines, failures };
}

/** The last line, from 0, that `point` holds: one that ends at the start of a line doesn't hold that line. */
function lastLineOf(point: PointRange): number {
  return point.endCharacter === 0 && point.endLine > point.startLine ? point.endLine - 1 : point.endLine;
}

/** Whether `outer` holds all of `inner`, and isn't the same span. */
function holds(outer: PointRange, inner: PointRange): boolean {
  const startsBefore =
    outer.startLine < inner.startLine || (outer.startLine === inner.startLine && outer.startCharacter <= inner.startCharacter);
  const endsAfter = outer.endLine > inner.endLine || (outer.endLine === inner.endLine && outer.endCharacter >= inner.endCharacter);
  const same =
    outer.startLine === inner.startLine &&
    outer.startCharacter === inner.startCharacter &&
    outer.endLine === inner.endLine &&
    outer.endCharacter === inner.endCharacter;
  return startsBefore && endsAfter && !same;
}

/**
 * For each line, from 0, the numbers of the innermost points that hold it: those that hold it and hold no other point
 * that holds it.
 */
export function innermostPoints(points: PointRange[]): Map<number, number[]> {
  const holding = new Map<number, number[]>();
  points.forEach((point, index) => {
    for (let line = point.startLine; line <= lastLineOf(point); line++) {
      holding.set(line, [...(holding.get(line) ?? []), index]);
    }
  });
  const innermost = new Map<number, number[]>();
  for (const [line, indexes] of holding) {
    innermost.set(
      line,
      indexes.filter((index) => !indexes.some((other) => other !== index && holds(points[index], points[other])))
    );
  }
  return innermost;
}

/** The coverage of the tests of the workspace, as their last runs that recorded it left it. */
export class CoverageModel {
  private readonly files = new Map<string, FilePoints>();
  private readonly tests = new Map<string, CoveredTest>();

  /**
   * Takes the points of a run's build, `event`, of the package or script in `directory`. A file whose points aren't
   * those of the run before has changed, so what other tests ran in it is dropped, as their numbers no longer name
   * the same places; each test the run runs reports its own again.
   */
  setPoints(directory: string, event: PointsEvent): void {
    for (const { file, points } of event.files) {
      const full = positionOf(directory, file, 1).path;
      const key = JSON.stringify(points);
      if (this.files.get(full)?.key !== key) {
        for (const test of this.tests.values()) {
          test.covered.delete(full);
          if (test.failedAt?.file === full) {
            test.failedAt = undefined;
          }
        }
      }
      this.files.set(full, {
        key,
        points: points.map(([line, column, endLine, endColumn]) => ({
          startLine: line - 1,
          startCharacter: column - 1,
          endLine: endLine - 1,
          endCharacter: endColumn - 1
        }))
      });
    }
  }

  /**
   * Takes what the test `id`, called `label`, ran in its run, `event`, of the package or script in `directory`, in
   * place of what it ran before, and for one that failed, where, with `message`. An event without `covered`, from a
   * run that didn't record coverage, leaves what the test ran before as it was.
   */
  setTest(id: string, label: string, directory: string, event: TestRunEvent, message: string): void {
    if (!event.covered) {
      return;
    }
    const covered = new Map<string, Set<number>>();
    for (const [file, numbers] of Object.entries(event.covered)) {
      covered.set(positionOf(directory, file, 1).path, new Set(numbers));
    }
    const at = event.failedAt && positionOf(directory, event.failedAt.file, event.failedAt.line, event.failedAt.column);
    this.tests.set(id, {
      label,
      passed: event.outcome === "passed",
      covered,
      failedAt: at && { file: at.path, line: at.line, character: at.character, message }
    });
  }

  /**
   * Takes what each test of `event` last ran, of the package or script in `directory`, carried onto the code as it is
   * now (`nanyx test --coverage`'s `coverage` object), in place of what the model had of it: so the lines of a test that
   * didn't run again move with their code, rather than being dropped when the file's points change. Each test is
   * named by its ID, `idOf` its full name. Gives the files whose marks it changed.
   */
  setCarried(directory: string, event: CoverageEvent, idOf: (name: string) => string): string[] {
    const files = new Set<string>();
    for (const test of event.tests) {
      const covered = new Map<string, Set<number>>();
      for (const [file, numbers] of Object.entries(test.covered)) {
        const full = positionOf(directory, file, 1).path;
        covered.set(full, new Set(numbers));
        files.add(full);
      }
      const at = test.failedAt && positionOf(directory, test.failedAt.file, test.failedAt.line, test.failedAt.column);
      if (at) {
        files.add(at.path);
      }
      this.tests.set(idOf(test.name), {
        label: test.name,
        passed: test.outcome === "passed",
        covered,
        failedAt: at && test.failedAt && { file: at.path, line: at.line, character: at.character, message: test.failedAt.message }
      });
    }
    return [...files];
  }

  /** Forgets every test's coverage and every file's points. */
  clear(): void {
    this.files.clear();
    this.tests.clear();
  }

  /** The files, full paths, that have points. */
  filesWithPoints(): string[] {
    return [...this.files.keys()];
  }

  /** The IDs of the tests that ran some point of `file`. */
  testsRunning(file: string): string[] {
    return [...this.tests].filter(([, test]) => (test.covered.get(file)?.size ?? 0) > 0).map(([id]) => id);
  }

  /** The marks of `file`'s lines: none for a file with no points. */
  marksOf(file: string): FileMarks {
    const points = this.files.get(file)?.points ?? [];
    const ranByPassing = new Set<number>();
    const ranByFailing = new Set<number>();
    const failures: Failure[] = [];
    for (const test of this.tests.values()) {
      for (const point of test.covered.get(file) ?? []) {
        (test.passed ? ranByPassing : ranByFailing).add(point);
      }
      if (test.failedAt?.file === file) {
        failures.push({ test: test.label, line: test.failedAt.line, character: test.failedAt.character, message: test.failedAt.message });
      }
    }
    const lines = new Map<number, LineState>();
    for (const [line, innermost] of innermostPoints(points)) {
      lines.set(
        line,
        innermost.some((point) => ranByFailing.has(point))
          ? "failed"
          : innermost.some((point) => ranByPassing.has(point))
            ? "passed"
            : "notRun"
      );
    }
    return { lines, failures };
  }

  /** `file`'s points as statements, each run if any test ran it, or if the test `id` did, when it is given. */
  statementsOf(file: string, id?: string): Statement[] {
    const points = this.files.get(file)?.points ?? [];
    const tests = id === undefined ? [...this.tests.values()] : [this.tests.get(id)].filter((test): test is CoveredTest => test !== undefined);
    const ran = new Set(tests.flatMap((test) => [...(test.covered.get(file) ?? [])]));
    return points.map((range, index) => ({ range, executed: ran.has(index) }));
  }
}
