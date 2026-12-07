using Microsoft.FSharp.Collections;
using Microsoft.FSharp.Core;
using Nanyx.Runtime;
using NyxCompiler;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Transpiler.Wasm;

/// <summary>
/// <c>nanyx test --format json</c>: what the test run reports, as one JSON object on each line of standard output, for a
/// tool such as an editor to read rather than the text a person reads. Each object has a <c>type</c>: a
/// <c>diagnostic</c> for each error or warning the build reports, then <c>start</c>, for a replay the <c>functions</c> it
/// may enter (see <see cref="WriteJsonFunctions"/>), a <c>test</c> for each test as it ends, and a <c>summary</c> last,
/// which a build that fails or a package with no tests writes too. With <c>--list</c>,
/// a <c>test</c> for each test the run would run, with no outcome, and a <c>summary</c>.
/// </summary>
internal static partial class CliCommands
{
    /// <summary>The value of <c>--format</c> that writes JSON.</summary>
    private const string JsonFormat = "json";

    /// <summary>The value of <c>--format</c> that writes text, as without it.</summary>
    private const string TextFormat = "text";

    /// <summary>Writes one object to <paramref name="writer"/>, on a line of its own, its members written by <paramref name="members"/>.</summary>
    private static void WriteJsonLine(TextWriter writer, Action<Utf8JsonWriter> members)
    {
        using var stream = new MemoryStream();
        // Written as the names are, backticks and all: the output is read as JSON, not put in a page.
        using (var json = new Utf8JsonWriter(stream, new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            json.WriteStartObject();
            members(json);
            json.WriteEndObject();
        }

        writer.WriteLine(Encoding.UTF8.GetString(stream.ToArray()));
    }

    /// <summary>
    /// Writes each of <paramref name="diagnostics"/> as a <c>diagnostic</c> object: its code, severity, headline, body,
    /// and where it is, file, line and column from 1, when it has a place, the file named from the package's root,
    /// <paramref name="root"/>, as a test's is; and <c>deferred</c>, whether a debug build runs in spite of it, which is
    /// what <paramref name="deferred"/> says of every error of the build.
    /// </summary>
    private static void WriteJsonDiagnostics(TextWriter writer, FSharpList<Diagnostic> diagnostics, bool deferred, string? root)
    {
        foreach (var diagnostic in diagnostics)
        {
            WriteJsonLine(writer, json =>
            {
                json.WriteString("type", "diagnostic");
                json.WriteString("code", diagnostic.Code);
                json.WriteString("severity", SeverityName(diagnostic.Severity));
                json.WriteString("headline", NyxCompiler.Diagnostics.headline(diagnostic));
                json.WriteString("message", diagnostic.Message);
                if (FSharpOption<Parser.Program.SourceSpan>.get_IsSome(diagnostic.Span))
                {
                    var span = diagnostic.Span.Value;
                    json.WriteString("file", PackageModulesModule.shownFile(SourceRoot(root), span.File));
                    json.WriteNumber("line", span.StartLine + 1);
                    json.WriteNumber("column", span.StartColumn + 1);
                }

                json.WriteBoolean("deferred", deferred && NyxCompiler.Diagnostics.isError(diagnostic));
            });
        }
    }

    /// <summary>A severity as the JSON writes it: <c>error</c>, <c>warning</c>, <c>info</c> or <c>hint</c>.</summary>
    private static string SeverityName(Severity severity) =>
        severity.IsWarning ? "warning" : severity.IsInfo ? "info" : severity.IsHint ? "hint" : "error";

    /// <summary>
    /// The <c>start</c> object: the package's or script's name, how many tests run, the seed, and how many errors are
    /// deferred; with <c>--impacted</c>, the tests that run, <c>impacted</c>, and how many don't, <c>notImpacted</c>.
    /// </summary>
    private static void WriteJsonStart(TextWriter writer, string name, int count, long seed, int deferredErrors, IEnumerable<string>? impacted = null, int notImpacted = 0) =>
        WriteJsonLine(writer, json =>
        {
            json.WriteString("type", "start");
            json.WriteString("name", name);
            json.WriteNumber("tests", count);
            json.WriteNumber("seed", seed);
            json.WriteNumber("deferredErrors", deferredErrors);
            // With --impacted, the tests a change reaches, which run, by their full names, and how many it doesn't.
            if (impacted is not null)
            {
                json.WriteStartArray("impacted");
                foreach (var test in impacted)
                {
                    json.WriteStringValue(test);
                }

                json.WriteEndArray();
                json.WriteNumber("notImpacted", notImpacted);
            }
        });

    /// <summary>
    /// The <c>test</c> object for <paramref name="run"/>: its full name as the text report shows it, its module and own
    /// name, where it is written, whether it is <c>#io</c>, the crash it expects (<c>crashes</c>), its <c>outcome</c>
    /// (<c>passed</c>, <c>failed</c>, <c>timedOut</c>, <c>didNotCrash</c>, or <c>crashedOtherwise</c> with the text it
    /// <c>expected</c>), what it printed (<c>output</c>) and wrote to its standard error (<c>errors</c>), each <c>dbg</c> it
    /// reached and value it showed (<c>dbg</c>), and each function it entered (<c>entered</c>); and for one that
    /// failed or crashed otherwise, a <c>failure</c>: its <c>kind</c> (<c>crashed</c>, <c>trapped</c>, <c>outOfMemory</c>, <c>stackOverflow</c>,
    /// <c>arithmetic</c>, <c>exited</c> or <c>other</c>), its message, the place of the program's code it crashed in, its
    /// file, line and column, its stack, innermost first, and for a failed <c>assert(a == b)</c>, the <c>expected</c> and
    /// <c>actual</c> values, <c>b</c> and <c>a</c>, as <c>dbg</c> prints them. A run with <c>--coverage</c> writes what
    /// the test ran too, through <paramref name="more"/> (see <see cref="WriteJsonCovered"/>).
    /// </summary>
    private static void WriteJsonTest(TextWriter writer, TestRun run, Action<Utf8JsonWriter>? more = null) =>
        WriteJsonLine(writer, json =>
        {
            WriteJsonTestFields(json, run.Test);
            switch (run.Outcome)
            {
                case var outcome when outcome.IsPassed:
                    json.WriteString("outcome", "passed");
                    break;
                case TestOutcome.TimedOut timedOut:
                    json.WriteString("outcome", "timedOut");
                    json.WriteNumber("timeoutSeconds", timedOut.Item.TotalSeconds);
                    break;
                case TestOutcome.Failed failed:
                    json.WriteString("outcome", "failed");
                    json.WritePropertyName("failure");
                    WriteJsonFailure(json, failed.Item, run.Compared);
                    break;
                case var outcome when outcome.IsDidNotCrash:
                    json.WriteString("outcome", "didNotCrash");
                    break;
                case TestOutcome.CrashedOtherwise otherwise:
                    json.WriteString("outcome", "crashedOtherwise");
                    json.WriteString("expected", otherwise.expected);
                    json.WritePropertyName("failure");
                    WriteJsonFailure(json, otherwise.error);
                    break;
            }

            json.WriteString("output", run.Output);
            json.WriteString("errors", run.Errors);
            // Each dbg it reached, in order, its file named as a failure's place names it, for an editor to show where
            // it is written. The output has them too, as the text report shows them.
            json.WriteStartArray("dbg");
            foreach (var hit in run.Dbg.Where(hit => !hit.Kind.IsFunctionEntered))
            {
                json.WriteStartObject();
                json.WriteString("file", hit.File);
                json.WriteNumber("line", hit.Line);
                json.WriteNumber("column", hit.Column);
                json.WriteString("value", hit.Text);
                // A value a replay shows (see `nanyx traces replay`), or a dbg the test writes.
                json.WriteString("kind", HitKindName(hit.Kind));
                json.WriteEndObject();
            }

            json.WriteEndArray();
            // Each function a replay entered, where it is written, of those its `functions` object lists.
            json.WriteStartArray("entered");
            foreach (var hit in run.Dbg.Where(hit => hit.Kind.IsFunctionEntered))
            {
                json.WriteStartObject();
                json.WriteString("file", hit.File);
                json.WriteNumber("line", hit.Line);
                json.WriteNumber("column", hit.Column);
                json.WriteEndObject();
            }

            json.WriteEndArray();
            more?.Invoke(json);
        });

    /// <summary>
    /// The fields a <c>test</c> object starts with, which say which test it is, as a run and a listing both write them:
    /// its full name, its module and own name, where it is written, whether it is <c>#io</c>, and the crash it expects.
    /// </summary>
    private static void WriteJsonTestFields(Utf8JsonWriter json, ListedTest test)
    {
        json.WriteString("type", "test");
        json.WriteString("name", Shown(test));
        json.WriteString("module", test.Module);
        json.WriteString("test", test.Name);
        json.WriteString("file", test.File);
        json.WriteNumber("line", test.Line);
        json.WriteNumber("column", test.Column);
        json.WriteBoolean("io", test.Io);
        WriteJsonCrashes(json, test.Crashes);
        // A row of a test marked @test(#cases(rows)): its number, from 1, and its values as they are written.
        if (FSharpOption<ListedRow>.get_IsSome(test.Row))
        {
            json.WriteNumber("row", test.Row.Value.Number);
            json.WriteString("values", test.Row.Value.Values);
        }
    }

    /// <summary>The <c>test</c> object for <paramref name="test"/> in a listing, <c>--list</c>: which test it is, with no outcome.</summary>
    private static void WriteJsonListedTest(TextWriter writer, ListedTest test) =>
        WriteJsonLine(writer, json => WriteJsonTestFields(json, test));

    /// <summary>
    /// Writes <c>crashes</c>, the crash the test is marked to expect: <c>null</c> for none, <c>{}</c> for any,
    /// <c>@test(#crashes)</c>, and <c>{"text": ...}</c> for one whose message contains the text (#3078).
    /// </summary>
    private static void WriteJsonCrashes(Utf8JsonWriter json, FSharpOption<Nanyx.Runtime.ExpectedCrash> crashes)
    {
        json.WritePropertyName("crashes");
        if (FSharpOption<Nanyx.Runtime.ExpectedCrash>.get_IsNone(crashes))
        {
            json.WriteNullValue();
            return;
        }

        json.WriteStartObject();
        if (crashes.Value is Nanyx.Runtime.ExpectedCrash.CrashContaining containing)
        {
            json.WriteString("text", containing.text);
        }

        json.WriteEndObject();
    }

    /// <summary>
    /// Writes why a test failed, <paramref name="error"/>, as an object (see <see cref="WriteJsonTest"/>), with what a
    /// failed <c>assert(a == b)</c> expected and what came back, <paramref name="compared"/>, when it has them.
    /// </summary>
    private static void WriteJsonFailure(Utf8JsonWriter json, RunError error, FSharpOption<Tuple<string, string>>? compared = null)
    {
        json.WriteStartObject();
        switch (error)
        {
            case RunError.Crashed crashed:
                json.WriteString("kind", "crashed");
                if (FSharpOption<string>.get_IsSome(crashed.message))
                {
                    json.WriteString("message", crashed.message.Value);
                }

                if (FSharpOption<Tuple<string, int, int>>.get_IsSome(crashed.place))
                {
                    var (file, line, column) = crashed.place.Value;
                    json.WritePropertyName("place");
                    json.WriteStartObject();
                    json.WriteString("file", file);
                    json.WriteNumber("line", line);
                    json.WriteNumber("column", column);
                    json.WriteEndObject();
                }

                if (compared is not null && FSharpOption<Tuple<string, string>>.get_IsSome(compared))
                {
                    json.WriteString("expected", compared.Value.Item1);
                    json.WriteString("actual", compared.Value.Item2);
                }

                WriteJsonStack(json, crashed.stack);
                break;
            case RunError.Trapped trapped:
                json.WriteString("kind", "trapped");
                json.WriteString("message", trapped.message);
                WriteJsonStack(json, trapped.stack);
                break;
            case RunError.ArithmeticError arithmetic:
                json.WriteString("kind", "arithmetic");
                json.WriteString("message", WasmRunner.describeFault(arithmetic.fault, arithmetic.functionName));
                WriteJsonStack(json, arithmetic.stack);
                break;
            case RunError.StackOverflow overflow:
                json.WriteString("kind", "stackOverflow");
                if (FSharpOption<string>.get_IsSome(overflow.functionName))
                {
                    json.WriteString("function", overflow.functionName.Value);
                }

                break;
            case RunError.Exited exited:
                json.WriteString("kind", "exited");
                json.WriteNumber("exitCode", exited.Item);
                break;
            case var _ when error.IsOutOfMemory:
                json.WriteString("kind", "outOfMemory");
                break;
            // A replayed trace's test asked for something the trace doesn't have (see `nanyx traces replay`).
            case RunError.ReplayDiverged diverged:
                json.WriteString("kind", "diverged");
                json.WriteString("message", diverged.message);
                WriteJsonStack(json, diverged.stack);
                break;
            default:
                json.WriteString("kind", "other");
                json.WriteString("message", error.ToString());
                break;
        }

        json.WriteEndObject();
    }

    /// <summary>Writes <paramref name="stack"/> as the array <c>stack</c>: each frame's function and, when it has one, its file and line.</summary>
    private static void WriteJsonStack(Utf8JsonWriter json, FSharpList<Frame> stack)
    {
        json.WritePropertyName("stack");
        json.WriteStartArray();
        foreach (var frame in stack)
        {
            json.WriteStartObject();
            json.WriteString("function", frame.Name);
            if (FSharpOption<Tuple<string, int>>.get_IsSome(frame.Place))
            {
                var (file, line) = frame.Place.Value;
                json.WriteString("file", file);
                json.WriteNumber("line", line);
            }

            json.WriteEndObject();
        }

        json.WriteEndArray();
    }

    /// <summary>
    /// The <c>summary</c> object, last: whether the tests were built and run, how many passed and failed, and the seed
    /// they ran with, when they ran.
    /// </summary>
    private static void WriteJsonSummary(TextWriter writer, bool built, int passed, int failed, long? seed) =>
        WriteJsonLine(writer, json =>
        {
            json.WriteString("type", "summary");
            json.WriteBoolean("built", built);
            json.WriteNumber("passed", passed);
            json.WriteNumber("failed", failed);
            if (seed is { } chosen)
            {
                json.WriteNumber("seed", chosen);
            }
        });
}
