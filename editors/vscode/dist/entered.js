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
exports.parseChannelLine = parseChannelLine;
exports.replayReport = replayReport;
exports.fadedRanges = fadedRanges;
const path = __importStar(require("path"));
/** One line of `nanyx run --dbg-to` as a function it lists or one it entered; none for a line that is neither. */
function parseChannelLine(line) {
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
    }
    catch {
        return undefined;
    }
}
/** `written` as a listed function, in the file `file`. */
function listedOf(written, file) {
    const listed = { file, line: written.line, column: written.column, endLine: written.endLine, endColumn: written.endColumn };
    return typeof written.name === "string" ? { ...listed, name: written.name } : listed;
}
/** The full path of `file`, as a replay names it: from `root`, the package's directory or the script's. */
function fromRoot(root, file) {
    return path.isAbsolute(file) ? file : path.join(root, file);
}
/**
 * What a replay reports, from `nanyx traces replay --format json`: the functions its `functions` event lists and those its
 * test entered, each file named from `root`.
 */
function replayReport(root, functions, entered) {
    return {
        functions: functions.map((listed) => listedOf(listed, fromRoot(root, listed.file))),
        entered: entered.map((place) => ({ ...place, file: fromRoot(root, place.file) }))
    };
}
/** The key of where a function starts. */
const startOf = (place) => `${place.file}:${place.line}:${place.column}`;
/** Whether `inner` is within `outer`, both of one file. */
function within(inner, outer) {
    const before = (line, column, otherLine, otherColumn) => line < otherLine || (line === otherLine && column <= otherColumn);
    return before(outer.line, outer.column, inner.line, inner.column) && before(inner.endLine, inner.endColumn, outer.endLine, outer.endColumn);
}
/**
 * The ranges to fade in each file `report` covers, by file: each function it lists that it didn't enter, but for one
 * within another it didn't enter, which fades with it. A def's function fades from the start of the def's line, which
 * `lineText` gives (by the file and the line, from 1), so that `def name =` fades with it; any other, a lambda, from where
 * it starts. Two functions listed at one place, a copy the compiler made of one, are entered if either is.
 */
function fadedRanges(report, lineText) {
    const entered = new Set(report.entered.map(startOf));
    const unentered = report.functions.filter((listed) => !entered.has(startOf(listed)));
    const outermost = unentered.filter((listed) => !unentered.some((other) => other !== listed && other.file === listed.file && startOf(other) !== startOf(listed) && within(listed, other)));
    const ranges = new Map();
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
//# sourceMappingURL=entered.js.map