using System.Text.Json;
using Microsoft.FSharp.Collections;
using Microsoft.FSharp.Core;
using Nanyx.Runtime;
using NyxCompiler;
using Parser.Program;
using Transpiler.Wasm;

/// <summary>
/// <c>nanyx test --coverage</c>: the coverage points of the test build, each place in the project's own files a test may
/// run (see <c>Coverage</c>), and which each test ran. The JSON report lists the points after <c>start</c>, as a
/// <c>points</c> object, and each <c>test</c> object gives those it ran, <c>covered</c>, and for one that failed, where,
/// <c>failedAt</c>; the text report ends with how many of each file's points the tests ran.
/// </summary>
internal static partial class CliCommands
{
    /// <summary>Where a coverage point is written: its line and column, counted from 1, and where it ends, just after its last character.</summary>
    private sealed record CoveragePoint(int Line, int Column, int EndLine, int EndColumn);

    /// <summary>
    /// The coverage points of a test build, by the file they are in, named as a failure's place names it, in the order
    /// the files' names sort; in each file, in the order they are written, each numbered by its place in its file's.
    /// </summary>
    private sealed class CoveragePoints
    {
        /// <summary>Each file's points.</summary>
        public SortedDictionary<string, List<CoveragePoint>> Files { get; } = new(StringComparer.Ordinal);

        /// <summary>Each point, by the number the build gives it: its file, and its number in its file.</summary>
        public List<(string File, int Index)> Numbered { get; } = [];

        /// <summary>Where each file's points start and end in its text, in the order of <see cref="Files"/>'s.</summary>
        public Dictionary<string, List<(int Start, int End)>> Offsets { get; } = new(StringComparer.Ordinal);

        /// <summary>The text of each file with points, its line endings made <c>\n</c>, as the parser reads it.</summary>
        public Dictionary<string, string> Texts { get; } = new(StringComparer.Ordinal);

        /// <summary>Each file with points as the coverage store compares it (see <c>CoverageStore.fileOf</c>).</summary>
        public FSharpMap<string, CoverageFile> Sources { get; set; } = MapModule.Empty<string, CoverageFile>();

        /// <summary>The point of <paramref name="file"/> that starts and ends where given, if it has one: its number in the file.</summary>
        public int? IndexAt(string file, int start, int end)
        {
            var index = Offsets.TryGetValue(file, out var offsets) ? offsets.IndexOf((start, end)) : -1;
            return index < 0 ? null : index;
        }

        /// <summary>The points <paramref name="ran"/>, numbers the build gives them, by file, each file's in order.</summary>
        public SortedDictionary<string, SortedSet<int>> ByFile(IEnumerable<int> ran)
        {
            var byFile = new SortedDictionary<string, SortedSet<int>>(StringComparer.Ordinal);
            foreach (var point in ran.Where(point => point < Numbered.Count))
            {
                var (file, index) = Numbered[point];
                if (!byFile.TryGetValue(file, out var indexes))
                {
                    byFile[file] = indexes = [];
                }

                indexes.Add(index);
            }

            return byFile;
        }
    }

    /// <summary>
    /// The coverage points of <paramref name="files"/>, full paths, that <paramref name="typed"/>, built with them as
    /// <c>WasmOptions.CoverageIn</c>, records, with those of the functions the build left out, from the files as written,
    /// each file named from <paramref name="root"/>, the package's root.
    /// </summary>
    private static CoveragePoints CoveragePointsOf(FSharpList<string> files, TypedModule typed, string? root)
    {
        var texts = new Dictionary<string, string>();
        var parsed = files
            .Where(File.Exists)
            .Select(file => (File: file, Parsed: Nanyx.LargeStack.run(FuncConvert.FromFunc(() => Api.parseModuleFile(file, SharedFiles.readText(file))))))
            .Where(each => each.Parsed.IsOk)
            .ToList();
        var spans = CodeGen.coveragePoints(files, typed, ListModule.OfSeq(parsed.Select(each => each.Parsed.ResultValue))).ToList();
        var located = spans
            .Select((span, number) =>
            {
                var (endLine, endColumn) = EndOf(span, texts);
                var file = PackageModulesModule.shownFile(SourceRoot(root), span.File);
                return (Number: number, File: file, Span: span, Point: new CoveragePoint(span.StartLine + 1, span.StartColumn + 1, endLine + 1, endColumn + 1));
            })
            .OrderBy(point => point.File, StringComparer.Ordinal)
            .ThenBy(point => point.Span.Start)
            .ThenByDescending(point => point.Span.End)
            .ToList();
        var points = new CoveragePoints();
        var numbered = new (string, int)[spans.Count];
        foreach (var (number, file, span, point) in located)
        {
            if (!points.Files.TryGetValue(file, out var inFile))
            {
                points.Files[file] = inFile = [];
                points.Offsets[file] = [];
            }

            numbered[number] = (file, inFile.Count);
            inFile.Add(point);
            points.Offsets[file].Add((span.Start, span.End));
        }

        points.Numbered.AddRange(numbered);
        // Each file as the coverage store compares it, its text read as `EndOf` read it.
        foreach (var (file, result) in parsed)
        {
            EndOf(new SourceSpan(file, 0, 0, 0, 0), texts);
            var shown = PackageModulesModule.shownFile(SourceRoot(root), file);
            points.Texts[shown] = texts[file];
            points.Sources = points.Sources.Add(shown, CoverageStore.fileOf(texts[file], result.ResultValue));
        }

        return points;
    }

    /// <summary>
    /// The <c>points</c> object, after <c>start</c>: each file with points, and each of its points, in order, as
    /// <c>[line, column, endLine, endColumn]</c>, counted from 1, the end just after its last character. A test's
    /// <c>covered</c> numbers them by their places in this list.
    /// </summary>
    private static void WriteJsonPoints(TextWriter writer, CoveragePoints points) =>
        WriteJsonLine(writer, json =>
        {
            json.WriteString("type", "points");
            json.WriteStartArray("files");
            foreach (var (file, inFile) in points.Files)
            {
                json.WriteStartObject();
                json.WriteString("file", file);
                json.WriteStartArray("points");
                foreach (var point in inFile)
                {
                    json.WriteStartArray();
                    json.WriteNumberValue(point.Line);
                    json.WriteNumberValue(point.Column);
                    json.WriteNumberValue(point.EndLine);
                    json.WriteNumberValue(point.EndColumn);
                    json.WriteEndArray();
                }

                json.WriteEndArray();
                json.WriteEndObject();
            }

            json.WriteEndArray();
        });

    /// <summary>
    /// Writes what a <c>test</c> object says of <paramref name="run"/>'s coverage: <c>covered</c>, each file whose points
    /// it ran, with their numbers in the file's list, and for a test that failed, <c>failedAt</c>, where (see
    /// <see cref="FailedAt"/>).
    /// </summary>
    private static void WriteJsonCovered(Utf8JsonWriter json, TestRun run, CoveragePoints points)
    {
        json.WriteStartObject("covered");
        var ran = FSharpOption<TestCoverage>.get_IsSome(run.Coverage) ? run.Coverage.Value.Ran : FSharpList<int>.Empty;
        foreach (var (file, indexes) in points.ByFile(ran))
        {
            json.WriteStartArray(file);
            foreach (var index in indexes)
            {
                json.WriteNumberValue(index);
            }

            json.WriteEndArray();
        }

        json.WriteEndObject();
        if (FailedAt(run, points) is var (failedFile, line, column))
        {
            json.WriteStartObject("failedAt");
            json.WriteString("file", failedFile);
            json.WriteNumber("line", line);
            json.WriteNumber("column", column);
            json.WriteEndObject();
        }
    }

    /// <summary>
    /// Where the test <paramref name="run"/> failed, in the files <paramref name="points"/> has, for an editor to mark:
    /// the place it crashed in, when it is one of them; or else the innermost frame of its stack in one of them, at the
    /// start of its line; or else, as for a test that ran out of time, the last point it ran. None for a test that passed
    /// or finished when it was to crash, which failed nowhere.
    /// </summary>
    private static (string File, int Line, int Column)? FailedAt(TestRun run, CoveragePoints points)
    {
        var error = run.Outcome switch
        {
            TestOutcome.Failed failed => failed.Item,
            TestOutcome.CrashedOtherwise otherwise => otherwise.error,
            _ => null
        };
        if (run.Outcome.IsPassed || run.Outcome.IsDidNotCrash)
        {
            return null;
        }

        if (error is RunError.Crashed { place: var place } && FSharpOption<Tuple<string, int, int>>.get_IsSome(place) && points.Files.ContainsKey(place.Value.Item1))
        {
            return (place.Value.Item1, place.Value.Item2, place.Value.Item3);
        }

        var stack = error switch
        {
            RunError.Crashed crashed => crashed.stack,
            RunError.Trapped trapped => trapped.stack,
            RunError.ArithmeticError arithmetic => arithmetic.stack,
            RunError.ReplayDiverged diverged => diverged.stack,
            _ => FSharpList<Frame>.Empty
        };
        foreach (var frame in stack)
        {
            if (FSharpOption<Tuple<string, int>>.get_IsSome(frame.Place) && points.Files.ContainsKey(frame.Place.Value.Item1))
            {
                return (frame.Place.Value.Item1, frame.Place.Value.Item2, 1);
            }
        }

        if (FSharpOption<TestCoverage>.get_IsSome(run.Coverage) && FSharpOption<int>.get_IsSome(run.Coverage.Value.Last) && run.Coverage.Value.Last.Value < points.Numbered.Count)
        {
            var (file, index) = points.Numbered[run.Coverage.Value.Last.Value];
            var point = points.Files[file][index];
            return (file, point.Line, point.Column);
        }

        return null;
    }

    /// <summary>
    /// Writes how many of the points <paramref name="points"/> has <paramref name="ran"/> names, by file, in all and in
    /// each file, as the text report ends: what every test's last run ran.
    /// </summary>
    private static void WriteCoverageSummary(TextWriter writer, CoveragePoints points, SortedDictionary<string, SortedSet<int>> ran)
    {
        var total = points.Files.Values.Sum(inFile => inFile.Count);
        var covered = ran.Values.Sum(indexes => indexes.Count);
        string Share(int part, int whole) => whole == 0 ? "100%" : $"{part * 100 / whole}%";
        writer.WriteLine();
        writer.WriteLine($"Coverage: {Share(covered, total)} of {Count(total, "point")} run");
        var width = points.Files.Keys.Select(file => file.Length).DefaultIfEmpty(0).Max();
        foreach (var (file, inFile) in points.Files)
        {
            var count = ran.TryGetValue(file, out var indexes) ? indexes.Count : 0;
            writer.WriteLine($"  {file.PadRight(width)}  {Share(count, inFile.Count),4} ({count}/{inFile.Count})");
        }
    }
}
