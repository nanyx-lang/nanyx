using NyxCompiler;
using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;

namespace Nanyx.LanguageServer.Handlers;

/// <summary>
/// Goes to the definition of the type of the value under the cursor (a def, a parameter, a pattern variable, a field
/// access), as the info view's type links do (see <see cref="InfoViewTypeLinks"/>): for a type with arguments,
/// <c>list(Point)</c>, to each type in it that has a definition (see <see cref="Definition.typeDefinitionsAt"/>), in this
/// document, another source file, or the standard library. Nothing is found in a document that does not type-check.
/// </summary>
public sealed class TypeDefinitionHandler : TypeDefinitionHandlerBase
{
    private readonly DocumentStore _documents;
    private readonly StandardLibrarySource _standardLibrary;

    public TypeDefinitionHandler(DocumentStore documents, StandardLibrarySource standardLibrary)
    {
        _documents = documents;
        _standardLibrary = standardLibrary;
    }

    public override Task<LocationOrLocationLinks?> Handle(TypeDefinitionParams request, CancellationToken cancellationToken) =>
        Task.FromResult(Compute(request));

    private LocationOrLocationLinks? Compute(TypeDefinitionParams request)
    {
        var document = _documents.TryGet(request.TextDocument.Uri);
        if (document?.Compiled is not { } compiled)
        {
            return null;
        }

        var locations = Definition.typeDefinitionsAt(document.FileName, compiled, document.Positions.ToOffset(request.Position))
            .Select(symbol => SourceLocations.Of(request.TextDocument.Uri, document, symbol.Declaration, _standardLibrary))
            .OfType<Location>()
            .Select(location => new LocationOrLocationLink(location))
            .ToList();
        return locations.Count == 0 ? null : new LocationOrLocationLinks(locations);
    }

    protected override TypeDefinitionRegistrationOptions CreateRegistrationOptions(
        TypeDefinitionCapability capability,
        ClientCapabilities clientCapabilities) =>
        new() { DocumentSelector = TextDocumentSyncHandler.Selector };
}
