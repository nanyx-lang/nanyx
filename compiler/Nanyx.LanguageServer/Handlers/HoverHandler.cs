using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using CompilerHover = NyxCompiler.Hover;
using Definition = NyxCompiler.Definition;
using LambdaCaptureHover = NyxCompiler.LambdaCaptureHover;
using ManifestEditing = NyxCompiler.ManifestEditing;

namespace Nanyx.LanguageServer.Handlers;

/// <summary>
/// Shows the inferred type of the expression under the pointer, read from the document's last compile that was
/// typed: this one even with type or name errors, where what failed has the type <c>???</c>. On a call's function name it shows the function's type instantiated at that call, and on a
/// declaration's own name (a def, a parameter, a pattern variable) the type of what it declares. On a name, the type
/// comes after it, with a top-level def's contexts: <c>def name: [Console] string -> ()</c>. On a type's name it
/// shows the type's definition instead, even inside an expression, and for a nominal type a sentence that says whether
/// it is protected or private and which module declares it. Nothing is shown in a top-level item edited since
/// that compile, nor in a document that has never been typed (see <see cref="OpenDocument.LastGood"/>). Below the
/// type comes the doc comment of the name there, if it has one, as Markdown (see <see cref="NyxCompiler.Documentation.Reader"/>):
/// on a record's field or a union's tag, the one its type's definition gives it.
/// On a module's name, in the document's <c>module</c> line, an import or an alias that qualifies a name, it shows
/// <c>module name</c> and the module's doc comment. On a dimension, in a type or its own declaration, it shows the
/// dimension's declaration and the units that make values of it, from the smallest to the largest; so does a measured
/// value's type. On the unit of a number with a unit, <c>ms</c> in <c>500ms</c>, or a unit's declaration, it shows the
/// unit's declaration, how many of its dimension's default storage units it is, and the dimension's units. In a
/// <c>.nyxp</c> manifest, on a field's name, it shows the field and its type, and its doc comment, as <c>nanyx/manifest</c>'s
/// types declare it (see <see cref="NyxCompiler.ManifestFields"/>).
/// </summary>
public sealed class HoverHandler : HoverHandlerBase
{
    private readonly DocumentStore _documents;
    private readonly ServerSettings _settings;
    private readonly StandardLibrarySource _standardLibrary;

    public HoverHandler(DocumentStore documents, ServerSettings settings, StandardLibrarySource standardLibrary)
    {
        _documents = documents;
        _settings = settings;
        _standardLibrary = standardLibrary;
    }

    public override Task<Hover?> Handle(HoverParams request, CancellationToken cancellationToken) =>
        Task.FromResult(Compute(request));

    private Hover? Compute(HoverParams request)
    {
        var document = _documents.TryGet(request.TextDocument.Uri);
        if (document is { IsManifest: true })
        {
            return ManifestHover(document, document.Positions.ToOffset(request.Position));
        }

        if (document?.LastGood is not { Compiled: { } compiled } lastGood
            || document.ToLastGood(document.Positions.ToOffset(request.Position)) is not { } offset)
        {
            return null;
        }

        if (CompilerHover.moduleAt(lastGood.FileName, compiled, offset)?.Value is { } module)
        {
            return ModuleHover(request, document, lastGood, offset, module);
        }

        // A unit, or a dimension's or unit's declaration, shows the units of its dimension, a built-in type's name
        // what the type is, `ok` that it is `#some()`, and a `???` what goes in its place. A type's name, in an annotation inside a block say, is
        // about the type, not the block around it.
        var info = CompilerHover.unitAt(compiled, offset)
            ?? CompilerHover.builtInTypeAt(compiled, offset)
            ?? CompilerHover.okAt(compiled, offset)
            ?? Definition.typeDefinitionAt(_settings.TypeNotation, lastGood.FileName, compiled, offset)
            ?? CompilerHover.importedValueAt(_settings.TypeNotation, lastGood.FileName, compiled, offset)
            ?? CompilerHover.holeAt(_settings.TypeNotation, compiled, offset)
            ?? CompilerHover.typeAt(_settings.TypeNotation, compiled, offset);
        if (info is null || document.FromLastGood(info.Value.Span.Start, info.Value.Span.End) is not { } span)
        {
            return null;
        }

        // On a lambda's `{` or its parameters, what it captures (#1651).
        var captures = compiled.Syntax?.Value is { } syntax ? LambdaCaptureHover.at(syntax, offset)?.Value : null;

        // The doc comment of the name there, if it has one: a field's or a tag's is its type's definition's.
        var reader = lastGood.DocReader(request.TextDocument.Uri, offset, _standardLibrary);
        var docs = Definition.symbolAt(lastGood.FileName, compiled, offset) is { } symbol
            ? reader.ForSymbol(symbol.Value)?.Value
            : (CompilerHover.fieldAt(compiled, offset) ?? CompilerHover.tagAt(compiled, offset))?.Value is { } part
                ? reader.ForPart(part.Item1, part.Item2)?.Value
                : null;
        return new Hover
        {
            Contents = new MarkedStringsOrMarkupContent(new MarkupContent
            {
                Kind = MarkupKind.Markdown,
                Value = $"```nanyx\n{info.Value.Type}\n```"
                    + (info.Value.Note?.Value is { } note ? $"\n\n{note}" : "")
                    + (captures is null ? "" : $"\n\n{captures}")
                    + (docs is null ? "" : $"\n\n---\n\n{docs}")
            }),
            Range = document.Positions.ToRange(span.Start, span.End)
        };
    }

    /// <summary>
    /// The hover on a module's name (see <see cref="CompilerHover.moduleAt"/>): <c>module name</c>, then the module's
    /// doc comment, if it has one.
    /// </summary>
    private Hover? ModuleHover(HoverParams request, OpenDocument document, OpenDocument lastGood, int offset, CompilerHover.ModuleHover module)
    {
        if (document.FromLastGood(module.Span.Start, module.Span.End) is not { } span)
        {
            return null;
        }

        var docs = lastGood.DocReader(request.TextDocument.Uri, offset, _standardLibrary).ForModule(module.File)?.Value;
        return new Hover
        {
            Contents = new MarkedStringsOrMarkupContent(new MarkupContent
            {
                Kind = MarkupKind.Markdown,
                Value = $"```nanyx\nmodule {module.Name}\n```" + (docs is null ? "" : $"\n\n---\n\n{docs}")
            }),
            Range = document.Positions.ToRange(span.Start, span.End)
        };
    }

    /// <summary>
    /// The hover on a field's name in a manifest (see <see cref="ManifestEditing.hoverAt"/>): the field, with the fields
    /// it is in, and its type, then its doc comment.
    /// </summary>
    private static Hover? ManifestHover(OpenDocument document, int offset) =>
        ManifestEditing.hoverAt(document.Positions.NormalizedText, offset)?.Value is { } field
            ? new Hover
            {
                Contents = new MarkedStringsOrMarkupContent(new MarkupContent
                {
                    Kind = MarkupKind.Markdown,
                    Value = $"```nanyx\n{field.Name}{(field.Type?.Value is { } type ? $": {type}" : "")}\n```"
                        + (string.IsNullOrEmpty(field.Description) ? "" : $"\n\n---\n\n{field.Description}")
                }),
                Range = document.Positions.ToRange(field.Start, field.End)
            }
            : null;

    protected override HoverRegistrationOptions CreateRegistrationOptions(
        HoverCapability capability,
        ClientCapabilities clientCapabilities) =>
        new() { DocumentSelector = TextDocumentSyncHandler.Selector };
}
