using Microsoft.FSharp.Collections;
using Microsoft.FSharp.Core;
using Nanyx.Runtime;
using Nanyx.Runtime.Debugging;
using NyxCompiler;
using Transpiler.Wasm;

/// <summary>
/// An expression evaluated where the debugger stopped a script (see <c>Evaluation</c>): a copy of the script, its
/// top-level code taken out and the expression's block put in, compiled and run apart from the paused program, with the
/// frame's locals the expression names rebuilt from how <c>dbg</c> wrote them, each checked to read back as it was.
/// </summary>
internal static partial class CliCommands
{
    /// <summary>
    /// How the debugger evaluates an expression where the script at <paramref name="scriptPath"/>, compiled for it to
    /// <paramref name="program"/>, stopped, finding the packages it names in <paramref name="store"/>. A frame in a file
    /// the script imports isn't evaluated in yet.
    /// </summary>
    internal static FSharpFunc<EvaluationRequest, FSharpResult<string, string>> ScriptEvaluator(PackageStore store, CompileResult program, string scriptPath, Func<string, string?> fileOf) =>
        FuncConvert.FromFunc<EvaluationRequest, FSharpResult<string, string>>(request =>
        {
            try
            {
                return EvaluateInScript(store, program, Path.GetFullPath(scriptPath), fileOf, request);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                return FSharpResult<string, string>.NewError($"The expression couldn't be evaluated: {ex.Message}");
            }
        });

    private static FSharpResult<string, string> EvaluateInScript(PackageStore store, CompileResult program, string scriptPath, Func<string, string?> fileOf, EvaluationRequest request)
    {
        FSharpResult<string, string> Fail(string message) => FSharpResult<string, string>.NewError(message);
        FSharpResult<string, string> Refuse(DiagnosticCode code, string message) => Fail($"error {code.Code}: {code.Title}: {message}");

        if (fileOf(request.File) is not { } frameFile || Path.GetFullPath(frameFile) != scriptPath)
        {
            return Fail($"An expression is evaluated in a frame of the script itself: this one is in {request.File}");
        }

        if (program.Typed is null || program.Syntax is null)
        {
            return Fail("The program wasn't checked, so an expression can't be evaluated in it");
        }

        var typed = program.Typed.Value;
        var source = File.ReadAllText(scriptPath).ReplaceLineEndings("\n");
        var offset = OffsetOfLine(source, request.Line);
        var types = Evaluation.localsAt(typed, scriptPath, offset);
        var names = ListModule.OfSeq(request.Locals.Select(local => local.Item1));
        // A local the source has in scope here that the frame wrote no value for: the program's code doesn't keep it at
        // this line, as when the compiler applied a function where it was bound. Unrefused, it would read as unknown.
        foreach (var name in Evaluation.mentioned(ListModule.OfSeq(types.Select(local => local.Key)), request.Expression))
        {
            if (!names.Contains(name))
            {
                return Refuse(DiagnosticCodes.ValueNotEvaluable, $"'{name}' can't be used: this frame has no value for it at this line, since the program's code doesn't keep it here");
            }
        }

        var rebuilt = new List<Tuple<string, FSharpOption<string>, string>>();
        foreach (var name in Evaluation.mentioned(names, request.Expression))
        {
            var text = request.Locals.First(local => local.Item1 == name).Item2;
            var type = types.TryFind(name);
            switch (Evaluation.rebuild(FuncConvert.FromFunc<Ty, FSharpOption<string>>(ty => Evaluation.typeText(typed.TypeDefs, ty)), name, type, text))
            {
                case Evaluation.Rebuilt.Refused refused:
                    return Refuse(DiagnosticCodes.ValueNotEvaluable, $"'{refused.name}' can't be used: {refused.reason}");
                case Evaluation.Rebuilt.Literal literal:
                    rebuilt.Add(Tuple.Create(literal.name, literal.typeText, literal.literal));
                    break;
            }
        }

        var (snippet, start) = Evaluation.snippetSource(source, program.Syntax.Value, typed.ScriptEntryValues, ListModule.OfSeq(rebuilt), request.Expression);
        var compiled = Script.compileSourceIn(store, scriptPath, snippet);
        // The errors in the expression's block are the expression's, or a local's that doesn't read back; any other is
        // the script's own, deferred as a debug build defers it.
        var blockLines = snippet[start..].Split('\n');
        var startLine = snippet[..start].Count(c => c == '\n') + 1;
        var own = compiled.Diagnostics.Where(diagnostic => Diagnostics.isError(diagnostic) && diagnostic.Span is { } span && span.Value.Start >= start).ToList();
        if (own.Count > 0)
        {
            var first = own[0];
            var line = first.Span!.Value.StartLine + 1 - startLine;
            var local = rebuilt.FirstOrDefault(binding => blockLines.ElementAtOrDefault(line)?.TrimStart().StartsWith($"def {binding.Item1}", StringComparison.Ordinal) == true);
            if (local is not null)
            {
                return Refuse(DiagnosticCodes.ValueNotEvaluable, $"'{local.Item1}' can't be used: its value doesn't read back as it was written ({first.Message})");
            }

            // The block is declared with no contexts, so what needs one is an effect the expression can't have.
            return first.Code == DiagnosticCodes.MissingContextMembers.Code || first.Code == DiagnosticCodes.UndeclaredContext.Code
                ? Refuse(DiagnosticCodes.EvaluationWithEffects, $"it needs the context '{first.Subject?.Value}', and an expression at a breakpoint can only call what is pure, so that evaluating it changes nothing outside ({first.Message})")
                : Fail($"error {first.Code}: {first.Title}{(first.Subject is { } subject ? $" '{subject.Value}'" : "")}: {first.Message}");
        }

        if (compiled.Typed is null)
        {
            return Fail("The expression couldn't be checked");
        }

        var options = new CodeGen.WasmOptions(false, true, false, FSharpOption<string>.None, true, false, crashToRuntime: true, dbgToEmbedder: true, exportStart: false, component: null, componentExports: FSharpList<Tuple<string, ComponentFunction>>.Empty, yieldAtEveryWait: false, frameDrops: false, showValuesIn: FSharpList<string>.Empty);
        var emitted = CodeGen.tryTranspileTypedModuleWith(options, compiled.Typed.Value);
        if (emitted.IsError)
        {
            return Fail($"error {emitted.ErrorValue.Code}: {emitted.ErrorValue.Title}: {emitted.ErrorValue.Message}");
        }

        using var errors = new StringWriter();
        if (!TryAssemble(errors, emitted.ResultValue, out var wasm))
        {
            return Fail(errors.ToString().Trim());
        }

        // Each `dbg` of the block, by its line: the locals' first, then the expression's.
        var hits = new Dictionary<int, string>();
        var input = Path.GetTempFileName();
        try
        {
            using var output = new MemoryStream();
            using var error = new MemoryStream();
            var outcome = WasmRunner.runBinaryWithDbg(
                ProgramIo.NewRedirected(input, output, error, FSharpList<Tuple<string, string>>.Empty),
                ListModule.OfSeq(["evaluate"]),
                FSharpList<string>.Empty,
                wasm,
                FuncConvert.FromFunc<DbgHit, bool>(hit =>
                {
                    if (hit.Line >= startLine)
                    {
                        hits[hit.Line] = hit.Text;
                    }

                    return true;
                }));
            if (outcome.IsError)
            {
                using var report = new StringWriter();
                ReportRunError(outcome.ErrorValue, report);
                var written = System.Text.Encoding.UTF8.GetString(error.ToArray()).Trim();
                return Fail($"The expression stopped: {(written != "" ? written : report.ToString().Trim())}");
            }
        }
        finally
        {
            File.Delete(input);
        }

        // Each local reads back as it was written, or the expression would see another value.
        var dbgLine = startLine + 3 + rebuilt.Count;
        foreach (var (binding, index) in rebuilt.Select((binding, index) => (binding, index)))
        {
            var original = request.Locals.First(local => local.Item1 == binding.Item1).Item2;
            if (!hits.TryGetValue(dbgLine + index, out var back) || back != original)
            {
                return Refuse(DiagnosticCodes.ValueNotEvaluable, $"'{binding.Item1}' can't be used: it is written {original}, which reads back as {back ?? "nothing"}");
            }
        }

        return hits.TryGetValue(dbgLine + rebuilt.Count, out var value)
            ? FSharpResult<string, string>.NewOk(value)
            : Fail("The expression gave no value");
    }

    /// <summary>The offset in <paramref name="source"/> of the first character that isn't a space on line <paramref name="line"/>, counted from 1.</summary>
    private static int OffsetOfLine(string source, int line)
    {
        var offset = 0;
        for (var current = 1; current < line && offset < source.Length; current++)
        {
            var next = source.IndexOf('\n', offset);
            offset = next < 0 ? source.Length : next + 1;
        }

        while (offset < source.Length && (source[offset] == ' ' || source[offset] == '\t'))
        {
            offset++;
        }

        return offset;
    }
}
