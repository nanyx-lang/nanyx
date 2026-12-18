using System.Text.Json;
using Microsoft.FSharp.Collections;
using Microsoft.FSharp.Core;
using Nanyx.Runtime;
using NyxCompiler;

/// <summary>
/// The coverage a project keeps of what its tests last ran (see <c>CoverageStore</c>), as <c>nanyx test --coverage</c>
/// uses it: to choose, with <c>--impacted</c>, the tests a change since reaches; to keep what each test that runs ran;
/// and to report every test's coverage, carried onto the code as it is now, in a <c>coverage</c> object, so that an
/// editor marks the lines of tests that didn't run again.
/// </summary>
internal static partial class CliCommands
{
    /// <summary>A test as the store names it: by its full name, as the report writes it.</summary>
    private static Covering CoveringOf(ListedTest test) => new("test", Shown(test));

    /// <summary>
    /// What the tests of a build were built with besides the project's own files, as one hash: the compiler's version,
    /// the manifest and the lockfile beside it, if any, and every other file of the build's code but the standard
    /// library's, whose version is the compiler's: a dependency's, as a local package's.
    /// </summary>
    private static string DependenciesOf(TypedModule typed, IEnumerable<string> ownFiles, string? packageRoot)
    {
        var own = ownFiles.ToHashSet(StringComparer.Ordinal);
        var parts = new List<string> { Toolchain.version };
        if (packageRoot is not null)
        {
            parts.AddRange(Directory.EnumerateFiles(packageRoot)
                .Where(file => file.EndsWith(".nyxp", StringComparison.Ordinal) || Path.GetFileName(file).Contains("lock", StringComparison.Ordinal))
                .Order(StringComparer.Ordinal)
                .Select(file => $"{Path.GetFileName(file)}\n{File.ReadAllText(file)}"));
        }

        parts.AddRange(PackageModulesModule.codeFiles(typed.Module)
            .Where(file => Path.IsPathRooted(file) && !own.Contains(file) && File.Exists(file))
            .Distinct()
            .Order(StringComparer.Ordinal)
            .Select(file => $"{file}\n{SharedFiles.readText(file)}"));
        return CoverageStore.hashOf(string.Join("\n\0", parts));
    }

    /// <summary>The offset in <paramref name="text"/> of <paramref name="line"/> and <paramref name="column"/>, counted from 1.</summary>
    private static int OffsetOf(string text, int line, int column)
    {
        var offset = 0;
        for (var at = 1; at < line && offset < text.Length; at++)
        {
            var end = text.IndexOf('\n', offset);
            offset = end < 0 ? text.Length : end + 1;
        }

        return Math.Min(text.Length, offset + Math.Max(0, column - 1));
    }

    /// <summary>The line and column, counted from 1, of <paramref name="offset"/> in <paramref name="text"/>.</summary>
    private static (int Line, int Column) PlaceOf(string text, int offset)
    {
        var lineStart = text.LastIndexOf('\n', Math.Max(0, Math.Min(text.Length, offset) - 1)) + 1;
        var line = 1 + text.Take(lineStart).Count(c => c == '\n');
        return (line, offset - lineStart + 1);
    }

    /// <summary>What a test that failed said, in a line or two, for an editor to show where it failed.</summary>
    private static string FailureTextOf(TestRun run) =>
        run.Outcome switch
        {
            TestOutcome.TimedOut timedOut => $"It ran for longer than {timedOut.Item.TotalSeconds:0.##} s, and was stopped",
            TestOutcome.Failed { Item: RunError.Crashed crashed } => FSharpOption<string>.get_IsSome(crashed.message) ? crashed.message.Value : "It crashed",
            TestOutcome.Failed { Item: RunError.Trapped trapped } => trapped.message,
            TestOutcome.Failed { Item: RunError.ArithmeticError arithmetic } => WasmRunner.describeFault(arithmetic.fault, arithmetic.functionName),
            TestOutcome.CrashedOtherwise otherwise => $"It crashed, without the message it expected, {otherwise.expected}",
            var outcome when outcome.IsDidNotCrash => "It finished, and was expected to crash",
            _ => "It failed"
        };

    /// <summary>
    /// A run's coverage, with what the project keeps of its tests' last runs: <paramref name="kept"/>, the store's root,
    /// or none when the run keeps nothing, as CI's and the standard library's don't.
    /// </summary>
    private sealed class CoverageSession(CoveragePoints points, string dependencies, string? kept, bool package)
    {
        private FSharpMap<Covering, CoveredEntry> _entries = kept is null ? MapModule.Empty<Covering, CoveredEntry>() : CoverageStore.load(kept);

        public CoveragePoints Points => points;

        /// <summary>Whether a change since its last run reaches <paramref name="test"/> (see <c>CoverageStore.impacted</c>).</summary>
        public bool Impacted(ListedTest test) =>
            CoverageStore.impacted(points.Sources, dependencies, _entries.TryFind(CoveringOf(test)));

        /// <summary>Keeps what <paramref name="run"/> ran, in place of what its test ran before.</summary>
        public void Record(TestRun run)
        {
            var ran = FSharpOption<TestCoverage>.get_IsSome(run.Coverage) ? run.Coverage.Value.Ran : FSharpList<int>.Empty;
            var ranPoints = ran
                .Where(number => number < points.Numbered.Count)
                .Select(number =>
                {
                    var (file, index) = points.Numbered[number];
                    var (start, end) = points.Offsets[file][index];
                    return Tuple.Create(file, start, end);
                });
            var failedAt = FailedAt(run, points) is var (failedFile, line, column) && points.Texts.TryGetValue(failedFile, out var text)
                ? FSharpOption<Tuple<string, int, string>>.Some(Tuple.Create(failedFile, OffsetOf(text, line, column), FailureTextOf(run)))
                : FSharpOption<Tuple<string, int, string>>.None;
            var covering = CoveringOf(run.Test);
            _entries = _entries.Add(covering, CoverageStore.entryOf(points.Sources, dependencies, covering, run.Outcome.IsPassed, ListModule.OfSeq(ranPoints), failedAt));
        }

        /// <summary>
        /// Keeps what the store holds, once the run has ended. A package's store keeps only the tests it has, <paramref name="tests"/>,
        /// as a test renamed or deleted is gone; a script's, which scripts beside it share, keeps every test.
        /// </summary>
        public void Save(IEnumerable<ListedTest> tests)
        {
            if (kept is null)
            {
                return;
            }

            if (package)
            {
                var names = tests.Select(CoveringOf).ToHashSet();
                _entries = MapModule.Filter(FuncConvert.FromFunc<Covering, CoveredEntry, bool>((covering, _) => covering.Kind != "test" || names.Contains(covering)), _entries);
            }

            CoverageStore.save(kept, _entries);
        }

        /// <summary>
        /// Each of <paramref name="tests"/> the store has, with the points it ran, by their numbers in their files' lists,
        /// and where it failed, from 1, with what it said, as its last run left them, carried onto the code as it is
        /// now: a point in an item that has changed since is left out.
        /// </summary>
        public IEnumerable<(ListedTest Test, bool Passed, SortedDictionary<string, SortedSet<int>> Covered, (string File, int Line, int Column, string Message)? FailedAt)> Carried(IEnumerable<ListedTest> tests)
        {
            foreach (var test in tests)
            {
                if (_entries.TryFind(CoveringOf(test)) is not { } found)
                {
                    continue;
                }

                var entry = found.Value;
                var (carried, failure) = CoverageStore.carried(points.Sources, entry);
                var covered = new SortedDictionary<string, SortedSet<int>>(StringComparer.Ordinal);
                foreach (var (file, start, end) in carried)
                {
                    if (points.IndexAt(file, start, end) is { } index)
                    {
                        if (!covered.TryGetValue(file, out var indexes))
                        {
                            covered[file] = indexes = [];
                        }

                        indexes.Add(index);
                    }
                }

                (string, int, int, string)? failedAt = null;
                if (FSharpOption<Tuple<string, int, string>>.get_IsSome(failure) && points.Texts.TryGetValue(failure.Value.Item1, out var text))
                {
                    var (line, column) = PlaceOf(text, failure.Value.Item2);
                    failedAt = (failure.Value.Item1, line, column, failure.Value.Item3);
                }

                yield return (test, entry.Passed, covered, failedAt);
            }
        }
    }

    /// <summary>
    /// The <c>coverage</c> object, before <c>summary</c>: each test of <paramref name="tests"/> the store has, those that
    /// didn't run among them, with its full <c>name</c>, <c>outcome</c>, <c>passed</c> or <c>failed</c>, the points it
    /// ran (<c>covered</c>, as a <c>test</c> object gives them), and for one that failed, <c>failedAt</c> with its
    /// <c>message</c>, as its last run left them, carried onto the code as it is now.
    /// </summary>
    private static void WriteJsonCoverage(TextWriter writer, CoverageSession session, IEnumerable<ListedTest> tests) =>
        WriteJsonLine(writer, json =>
        {
            json.WriteString("type", "coverage");
            json.WriteStartArray("tests");
            foreach (var (test, passed, covered, failedAt) in session.Carried(tests))
            {
                json.WriteStartObject();
                json.WriteString("name", Shown(test));
                json.WriteString("outcome", passed ? "passed" : "failed");
                json.WriteStartObject("covered");
                foreach (var (file, indexes) in covered)
                {
                    json.WriteStartArray(file);
                    foreach (var index in indexes)
                    {
                        json.WriteNumberValue(index);
                    }

                    json.WriteEndArray();
                }

                json.WriteEndObject();
                if (failedAt is var (failedFile, line, column, message))
                {
                    json.WriteStartObject("failedAt");
                    json.WriteString("file", failedFile);
                    json.WriteNumber("line", line);
                    json.WriteNumber("column", column);
                    json.WriteString("message", message);
                    json.WriteEndObject();
                }

                json.WriteEndObject();
            }

            json.WriteEndArray();
        });
}
