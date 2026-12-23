/**
 * The model of the Timeline view, apart from VS Code (`timelineView.ts` shows it): a browser app's steps as `nanyx run`
 * relays them from its page (see `timelineClient.ts`), which one is selected, whether the app is paused, and the
 * selected step's model as a tree, as the debugger's Variables view draws a value, with what differs from the step
 * before marked.
 */

/**
 * A value as `dbg` writes it, read back as the debugger reads one (`ValueTree` in the compiler's runtime): its text, and
 * its parts, each with the name the Variables view gives it. A value with no parts is a leaf.
 */
export interface ValueTree {
  text: string;
  parts: [string, ValueTree][];
}

const leaf = (text: string): ValueTree => ({ text, parts: [] });

/**
 * The parts of `text` separated by `separator` where nothing is open around it: brackets, a string, a char, or a value
 * written by its type, `<function int -> int>`, whose `->` closes nothing, as a map's `=>` doesn't. None when something
 * opened is never closed, or something closes what wasn't opened.
 */
export function split(separator: string, text: string): string[] | undefined {
  const parts: string[] = [];
  let current = "";
  let depth = 0;
  let i = 0;
  while (i < text.length) {
    const c = text[i];
    if (c === '"' || c === "'") {
      // A string or a char, with its escapes, to its closing quote.
      current += c;
      i++;
      while (i < text.length && text[i] !== c) {
        if (text[i] === "\\" && i + 1 < text.length) {
          current += text[i] + text[i + 1];
          i += 2;
        } else {
          current += text[i];
          i++;
        }
      }
      if (i >= text.length) return undefined;
      current += c;
      i++;
    } else if (c === "(" || c === "[" || c === "<") {
      depth++;
      current += c;
      i++;
    } else if (c === ">" && i > 0 && (text[i - 1] === "-" || text[i - 1] === "=")) {
      current += c;
      i++;
    } else if (c === ")" || c === "]" || c === ">") {
      depth--;
      if (depth < 0) return undefined;
      current += c;
      i++;
    } else if (depth === 0 && text.startsWith(separator, i)) {
      parts.push(current);
      current = "";
      i += separator.length;
    } else {
      current += c;
      i++;
    }
  }
  if (depth !== 0) return undefined;
  parts.push(current);
  return parts;
}

/** Whether `text` is wholly one group opened by `opening` and closed by `closing`: `(1, 2)`, not `(1) + (2)`. */
function isGroup(opening: string, closing: string, text: string): boolean {
  return text.length >= 2 && text[0] === opening && text[text.length - 1] === closing && split("\u0000", text.slice(1, -1)) !== undefined;
}

/** The name a part written `name = value` gives, and its value, if it is one: a record's field. */
function field(part: string): [string, string] | undefined {
  const halves = split(" = ", part);
  if (halves?.length !== 2) return undefined;
  const name = halves[0].trim();
  return name !== "" && /^[\p{L}\p{N}_` ]+$/u.test(name) ? [name, halves[1].trim()] : undefined;
}

/** The name `text` starts with (a nominal type's, `Map`, `Set`), and what follows it. */
function leadingName(text: string): [string, string] | undefined {
  const match = /^\p{L}[\p{L}\p{N}_.]*/u.exec(text);
  return match ? [match[0], text.slice(match[0].length)] : undefined;
}

/**
 * `text`, as `dbg` writes a value, as a tree, as the debugger reads it: a record into its fields, a tuple into its places,
 * a tag into its payload's parts, a list into `[0]`, `[1]` and so on, a map into its entries by key, a set or an array
 * into its elements, and a nominal type into its shape's parts. Anything else, or anything it can't read, is a leaf.
 */
export function parseValue(text: string): ValueTree {
  text = text.trim();
  const partsOf = (inner: string) => (split(", ", inner) ?? [inner]).filter((part) => part.trim() !== "");
  if (text === "()" || text === "") return leaf(text);
  if (isGroup("(", ")", text)) {
    const parts = partsOf(text.slice(1, -1));
    // One value in brackets is that value.
    if (parts.length !== 1 || field(parts[0]) !== undefined) {
      return {
        text,
        parts: parts.map((part, index): [string, ValueTree] => {
          const named = field(part);
          return named ? [named[0], parseValue(named[1])] : [String(index), parseValue(part)];
        })
      };
    }
  }
  if (isGroup("[", "]", text)) {
    return { text, parts: partsOf(text.slice(1, -1)).map((part, index): [string, ValueTree] => [`[${index}]`, parseValue(part)]) };
  }
  if (text.startsWith("#")) {
    // A tag, with its payload's parts: one whose payload is a number or a string is a leaf, which says it all.
    const open = text.indexOf("(");
    if (open > 0 && isGroup("(", ")", text.slice(open))) {
      let payload = parseValue(text.slice(open));
      if (payload.parts.length === 0) payload = parseValue(text.slice(open + 1, -1));
      return { text, parts: payload.parts };
    }
    return leaf(text);
  }
  const named = leadingName(text);
  if (named && isGroup("[", "]", named[1])) {
    // A map's entries by their keys, a set's or an array's elements by their places.
    const entries = partsOf(named[1].slice(1, -1));
    return {
      text,
      parts: entries.map((entry, index): [string, ValueTree] => {
        const pair = split(" => ", entry);
        return pair?.length === 2 ? [pair[0].trim(), parseValue(pair[1])] : [`[${index}]`, parseValue(entry)];
      })
    };
  }
  if (named && isGroup("(", ")", named[1])) {
    // A nominal type is written by its name around its shape, whose parts it has.
    return { text, parts: parseValue(named[1]).parts };
  }
  return leaf(text);
}

/** What a part of a step's model is next to the step before's: the same, changed, or not there before. */
export type Change = "same" | "changed" | "added";

/**
 * A part of the selected step's model, as the tree shows it: its name, its value, what it is next to the step before's
 * part of the same name, and whether something inside it changed though it isn't all changed. `path` names it from the
 * model, its parts' names joined by `/`.
 */
export interface ModelNode {
  name: string;
  path: string;
  value: ValueTree;
  change: Change;
  changedInside: boolean;
}

/** `value`'s part named `name`, if it has one. */
const partNamed = (value: ValueTree | undefined, name: string) => value?.parts.find(([part]) => part === name)?.[1];

/**
 * Whether anything in `value` differs from `before`, part by part: a leaf by its text, a value with parts by its parts,
 * the names of which must be the same too.
 */
export function differs(value: ValueTree, before: ValueTree | undefined): boolean {
  if (before === undefined) return true;
  if (value.parts.length === 0 || before.parts.length === 0) return value.text !== before.text;
  if (value.parts.length !== before.parts.length) return true;
  return value.parts.some(([name, part], index) => before.parts[index][0] !== name || differs(part, before.parts[index][1]));
}

/** The node of `value`, the part named `name` at `path`, next to `before`, the step before's part of that name. */
export function nodeOf(name: string, path: string, value: ValueTree, before: ValueTree | undefined, firstStep: boolean): ModelNode {
  if (firstStep) return { name, path, value, change: "same", changedInside: false };
  if (before === undefined) return { name, path, value, change: "added", changedInside: false };
  const changed = differs(value, before);
  // A value with parts is marked through the parts that changed, unless it is a leaf, or its parts are no longer the same.
  const sameShape = value.parts.length > 0 && before.parts.length === value.parts.length && value.parts.every(([part], index) => before.parts[index][0] === part);
  return { name, path, value, change: changed && !sameShape ? "changed" : "same", changedInside: changed && sameShape };
}

/** How many parts the tree shows at once under a value: more are put into groups of this many, as the debugger does. */
export const pageSize = 100;

/** A group of a long value's parts, `[start, end)`, which expands into them. */
export interface PartRange {
  path: string;
  start: number;
  end: number;
  changedInside: boolean;
}

/**
 * What the tree shows under `node`, of the model `value` next to the step before's model `before`: its parts, each a
 * node, or for a value of more than `pageSize` parts, groups of them, each of `pageSize`; under a group, `range`, the
 * parts in it.
 */
export function childrenOf(node: ModelNode, before: ValueTree | undefined, firstStep: boolean, range?: { start: number; end: number }): (ModelNode | PartRange)[] {
  const parts = node.value.parts;
  const beforeValue = node.change === "added" ? undefined : before;
  const nodeAt = (index: number) => {
    const [name, part] = parts[index];
    return nodeOf(name, `${node.path}/${name}`, part, partNamed(beforeValue, name), firstStep);
  };
  if (range !== undefined) {
    return Array.from({ length: range.end - range.start }, (_, offset) => nodeAt(range.start + offset));
  }
  if (parts.length <= pageSize) return parts.map((_, index) => nodeAt(index));
  const groups: PartRange[] = [];
  for (let start = 0; start < parts.length; start += pageSize) {
    const end = Math.min(start + pageSize, parts.length);
    const changedInside = parts.slice(start, end).some(([name, part]) => !firstStep && (node.change === "added" || differs(part, partNamed(beforeValue, name))));
    groups.push({ path: `${node.path}/[${start}..${end - 1}]`, start, end, changedInside });
  }
  return groups;
}

/** The value of the part at `path` of `model`, a path a node of it gives (see `ModelNode`). */
export function valueAt(model: ValueTree | undefined, path: string): ValueTree | undefined {
  if (model === undefined) return undefined;
  let value: ValueTree | undefined = model;
  for (const name of path.split("/").slice(1)) {
    value = partNamed(value, name);
    if (value === undefined) return undefined;
  }
  return value;
}

/** A step of the timeline: its number, from 0, the first model's, and the message `update` was given for it, as `dbg` writes it. */
export interface Step {
  number: number;
  message: string;
}

/**
 * The steps of an app's timeline as the view knows them, which one is selected, and whether the app is paused. While it
 * runs, the newest step is selected, so the view follows it.
 */
export class Steps {
  private steps: Step[] = [];
  private chosen: number | undefined;
  paused = false;

  /** The steps known, in order. */
  get all(): readonly Step[] {
    return this.steps;
  }

  /** How many steps there are. */
  get count(): number {
    return this.steps.length;
  }

  /** The number of the selected step: the one chosen while paused, or else the newest. None with no steps. */
  get selected(): number | undefined {
    if (this.steps.length === 0) return undefined;
    return this.paused && this.chosen !== undefined && this.chosen < this.steps.length ? this.chosen : this.steps.length - 1;
  }

  /**
   * The step numbers of the steps the app has that the view doesn't, now that it has `count`: those after the last it
   * knows. When it has fewer than the view knows, as after the page reloaded or the app resumed from an earlier step
   * elsewhere, the view starts again from none, and asks for them all.
   */
  missing(count: number): number[] {
    if (count < this.steps.length) {
      this.steps = [];
      this.chosen = undefined;
    }
    return Array.from({ length: count - this.steps.length }, (_, offset) => this.steps.length + offset);
  }

  /** Adds `steps`, those `missing` gave, in order; one already known is left as it is. */
  add(steps: Step[]): void {
    for (const step of steps) {
      if (step.number === this.steps.length) this.steps.push(step);
    }
  }

  /** Chooses step `number`, which pauses the app showing it. */
  choose(number: number): void {
    if (this.steps.length === 0) return;
    this.chosen = Math.max(0, Math.min(number, this.steps.length - 1));
    this.paused = true;
  }

  /** The app is paused at its newest step. */
  pause(): void {
    this.chosen = this.steps.length - 1;
    this.paused = true;
  }

  /** The app carries on from where it was. */
  resume(): void {
    this.paused = false;
    this.chosen = undefined;
  }

  /** The app carries on from step `number`, and the steps after it are dropped. */
  resumeFrom(number: number): void {
    this.steps = this.steps.slice(0, number + 1);
    this.resume();
  }

  /** Forgets every step, as when the app's page goes away. */
  clear(): void {
    this.steps = [];
    this.chosen = undefined;
    this.paused = false;
  }
}

/**
 * The step the page's `carry` command answered, `answer`, as `nanyx run --debug --step` reads it: the model before the
 * step and its message, as `browser.carry` writes them, and what its effects were answered with,
 * `(model=#value(…),message=#value(…),raw="…")`; or why it can't be debugged, which the page says in its place, as for
 * the first step, or a model that couldn't be carried.
 */
export function carriedStep(answer: string): { ok: true; text: string } | { ok: false; reason: string } {
  const text = answer.trim();
  if (!text.startsWith("(model=")) return { ok: false, reason: text };
  const unwritable = /(model|message)=#unwritable/.exec(text);
  if (unwritable) {
    const why = /path="([^"]*)",reason="([^"]*)"/.exec(text.slice(unwritable.index));
    return { ok: false, reason: `its ${unwritable[1]} can't be carried${why ? `: ${why[1]} ${why[2]}` : ""}` };
  }
  return { ok: true, text };
}