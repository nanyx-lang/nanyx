using Microsoft.FSharp.Collections;
using NyxCompiler;
using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;

namespace Nanyx.LanguageServer.Handlers;

/// <summary>
/// Goes to where the context under the cursor is given: each definition attached to a type that makes its instance
/// (<c>def Point.compare</c> for <c>Ord</c>), and each <c>use</c> that loads it; on a context's member, each such
/// definition of that member (see <see cref="Implementations.ofSymbol"/>). In a source file of a package, every file of
/// the package is searched, as Find All References searches them; elsewhere, only the document's own compile. The
/// standard library's definitions are among them for a context of its own, such as the prelude's <c>Ord</c>.
/// </summary>
public sealed class ImplementationHandler : ImplementationHandlerBase
{
    private readonly DocumentStore _documents;
    private readonly StandardLibrarySource _standardLibrary;

    public ImplementationHandler(DocumentStore documents, StandardLibrarySource standardLibrary)
    {
        _documents = documents;
        _standardLibrary = standardLibrary;
    }

    public override Task<LocationOrLocationLinks?> Handle(ImplementationParams request, CancellationToken cancellationToken) =>
        Task.FromResult(Compute(request));

    private LocationOrLocationLinks? Compute(ImplementationParams request)
    {
        var document = _documents.TryGet(request.TextDocument.Uri);
        if (document?.Compiled is not { } compiled
            || Definition.symbolAt(document.FileName, compiled, document.Positions.ToOffset(request.Position)) is not { } symbol)
        {
            return null;
        }

        var results = _documents.CompilePackage(document.FileName) is { } package
            ? package.Select(file => file.Result)
            : [compiled];
        var locations = Implementations.ofSymbol(ListModule.OfSeq(results), symbol.Value)
            .Select(span => span.File == document.FileName
                ? SourceLocations.Of(request.TextDocument.Uri, document, span, _standardLibrary)
                : SourceLocations.Of(span, _documents, _standardLibrary))
            .OfType<Location>()
            .Select(location => new LocationOrLocationLink(location))
            .ToList();
        return new LocationOrLocationLinks(locations);
    }

    protected override ImplementationRegistrationOptions CreateRegistrationOptions(
        ImplementationCapability capability,
        ClientCapabilities clientCapabilities) =>
        new() { DocumentSelector = TextDocumentSyncHandler.Selector };
}
