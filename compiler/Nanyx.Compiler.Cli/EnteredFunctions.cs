using System.Text.Json;
using Microsoft.FSharp.Collections;
using Microsoft.FSharp.Core;
using Nanyx.Runtime;
using NyxCompiler;
using Parser.Program;
using Transpiler.Wasm;

/// <summary>
/// The functions a run that shows values reports entering (see <c>ShownValues</c>), as the JSON a tool reads: each
/// function of the program's own files it could enter, listed before it runs, and each it entered, as the run goes, so
/// that an editor fades those it didn't.
/// </summary>
internal static partial class CliCommands
{
    /// <summary>What a hit's <c>kind</c> is written as: <c>dbg</c>, <c>value</c> or <c>entered</c>.</summary>
    private static string HitKindName(HitKind kind) =>
        kind.IsValueShown ? "value" : kind.IsFunctionEntered ? "entered" : "dbg";

    /// <summary>
    /// Writes where <paramref name="function"/> is written, its file named <paramref name="file"/>: the line and column
    /// it starts and ends at, counted from 1, the end just after its last character, and the name of the def whose value
    /// it is, if it is one.
    /// </summary>
    private static void WriteJsonFunctionFields(Utf8JsonWriter json, ShownValues.ShownFunction function, string file, Dictionary<string, string> texts)
    {
        var (endLine, endColumn) = EndOf(function.Span, texts);
        json.WriteString("file", file);
        json.WriteNumber("line", function.Span.StartLine + 1);
        json.WriteNumber("column", function.Span.StartColumn + 1);
        json.WriteNumber("endLine", endLine + 1);
        json.WriteNumber("endColumn", endColumn + 1);
        if (FSharpOption<string>.get_IsSome(function.Definition))
        {
            json.WriteString("name", function.Definition.Value);
        }
    }

    /// <summary>
    /// The <c>functions</c> object a replay writes after <c>start</c>, for <c>nanyx traces replay --format json</c>: each of
    /// <paramref name="functions"/>, its file named from <paramref name="root"/> as a hit's is.
    /// </summary>
    private static void WriteJsonFunctions(TextWriter writer, IEnumerable<ShownValues.ShownFunction> functions, string? root)
    {
        var texts = new Dictionary<string, string>();
        WriteJsonLine(writer, json =>
        {
            json.WriteString("type", "functions");
            json.WriteStartArray("functions");
            foreach (var function in functions)
            {
                json.WriteStartObject();
                WriteJsonFunctionFields(json, function, PackageModulesModule.shownFile(SourceRoot(root), function.Span.File), texts);
                json.WriteEndObject();
            }

            json.WriteEndArray();
        });
    }

    /// <summary>
    /// The functions of <paramref name="files"/>, full paths, that <paramref name="typed"/>, built to show their values,
    /// may enter, with what the files as written say of them (see <c>ShownValues.withSource</c>): every function of
    /// theirs, for an editor to fade those a run didn't enter.
    /// </summary>
    private static IEnumerable<ShownValues.ShownFunction> ShownFunctionsOf(FSharpList<string> files, TypedModule typed)
    {
        var parsed = files
            .Where(File.Exists)
            .Select(file => Nanyx.LargeStack.run(FuncConvert.FromFunc(() => Api.parseModuleFile(file, SharedFiles.readText(file)))))
            .Where(result => result.IsOk)
            .Select(result => result.ResultValue);
        return ShownValues.withSource(ListModule.OfSeq(parsed), CodeGen.shownFunctions(files, typed));
    }

    /// <summary>
    /// The line and column, counted from 0, where <paramref name="span"/> ends, read from its file's text with its line
    /// endings made <c>\n</c>, as the parser reads it, which <paramref name="texts"/> keeps once read.
    /// </summary>
    private static (int Line, int Column) EndOf(SourceSpan span, Dictionary<string, string> texts)
    {
        if (!texts.TryGetValue(span.File, out var text))
        {
            text = File.Exists(span.File) ? SharedFiles.readText(span.File).Replace("\r\n", "\n").Replace('\r', '\n') : "";
            texts[span.File] = text;
        }

        var (line, column) = (span.StartLine, span.StartColumn);
        for (var at = span.Start; at < span.End && at < text.Length; at++)
        {
            (line, column) = text[at] == '\n' ? (line + 1, 0) : (line, column + 1);
        }

        return (line, column);
    }
}
