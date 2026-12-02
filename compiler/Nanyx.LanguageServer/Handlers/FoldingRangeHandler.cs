using NyxCompiler;
using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;

namespace Nanyx.LanguageServer.Handlers;

/// <summary>
/// Where a document folds, from its parse alone, so it answers while the file has type errors (see
/// <see cref="Folding.ofSource"/>): the runs of imports, as imports, so that "Fold All Imports" folds them; doc comments
/// and runs of comments, as comments, a doc comment shown folded as its first sentence; and each top-level def, type and
/// module block, match and arm, lambda, record, list or table literal and string that spans lines. A text that does not
/// parse folds as the last text that was typed did, less the top-level items edited since, as the outline does.
/// </summary>
public sealed class FoldingRangeHandler : FoldingRangeHandlerBase
{
    private readonly DocumentStore _documents;

    public FoldingRangeHandler(DocumentStore documents)
    {
        _documents = documents;
    }

    public override Task<Container<FoldingRange>?> Handle(FoldingRangeRequestParam request, CancellationToken cancellationToken) =>
        Task.FromResult(Compute(request));

    private Container<FoldingRange>? Compute(FoldingRangeRequestParam request)
    {
        if (_documents.TryGet(request.TextDocument.Uri) is not { IsManifest: false } document)
        {
            return null;
        }

        if (Folding.ofSource(document.FileName, document.Text)?.Value is { } folds)
        {
            return new Container<FoldingRange>(folds.Select(fold => ToRange(fold, (start, last) => (start, last), document)).OfType<FoldingRange>());
        }

        if (document.LastGood is { } lastGood && lastGood != document
            && Folding.ofSource(lastGood.FileName, lastGood.Text)?.Value is { } lastGoodFolds)
        {
            return new Container<FoldingRange>(lastGoodFolds.Select(fold => ToRange(fold, document.FromLastGood, document)).OfType<FoldingRange>());
        }

        return null;
    }

    /// <summary>
    /// The range of <paramref name="fold"/>, with its offsets moved into the document's text by <paramref name="map"/>;
    /// <c>null</c> if they cannot be, because what it folds has been edited since, or it no longer spans lines.
    /// </summary>
    private static FoldingRange? ToRange(Folding.Fold fold, Func<int, int, (int Start, int End)?> map, OpenDocument document)
    {
        if (map(fold.Start, fold.Last) is not { } span)
        {
            return null;
        }

        var start = document.Positions.ToRange(span.Start, span.Start).Start.Line;
        var end = document.Positions.ToRange(span.End, span.End).Start.Line;
        if (end <= start)
        {
            return null;
        }

        return new FoldingRange
        {
            StartLine = start,
            EndLine = end,
            Kind = fold.Kind.Tag switch
            {
                Folding.FoldKind.Tags.Imports => FoldingRangeKind.Imports,
                Folding.FoldKind.Tags.Comment => FoldingRangeKind.Comment,
                _ => FoldingRangeKind.Region
            },
            CollapsedText = fold.Collapsed?.Value
        };
    }

    protected override FoldingRangeRegistrationOptions CreateRegistrationOptions(
        FoldingRangeCapability capability,
        ClientCapabilities clientCapabilities) =>
        new() { DocumentSelector = TextDocumentSyncHandler.Selector };
}
