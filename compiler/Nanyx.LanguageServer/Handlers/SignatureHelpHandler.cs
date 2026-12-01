using NyxCompiler;
using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using SignatureHelp = OmniSharp.Extensions.LanguageServer.Protocol.Models.SignatureHelp;

namespace Nanyx.LanguageServer.Handlers;

/// <summary>
/// Shows the signature of what a call calls while its arguments are written: a def, a context's member or a type's
/// constructor, as hover writes it, with its parameters' defaults and <c>?</c>, the parameter the cursor is in, and the
/// named parameters still to give, those with no default first (see <see cref="SignatureHelp.at"/>). The call is read from
/// the text (see <see cref="CompletionContext.CallAt"/>), which often does not parse while it is written, and what it calls
/// from the document's last compile that was typed, at the place there nearest the call (see
/// <see cref="OpenDocument.NearestInLastGood"/>). Opened by <c>(</c> and moved on by <c>,</c>.
/// </summary>
public sealed class SignatureHelpHandler : SignatureHelpHandlerBase
{
    private readonly DocumentStore _documents;
    private readonly ServerSettings _settings;

    public SignatureHelpHandler(DocumentStore documents, ServerSettings settings)
    {
        _documents = documents;
        _settings = settings;
    }

    public override Task<SignatureHelp?> Handle(SignatureHelpParams request, CancellationToken cancellationToken) =>
        Task.FromResult(Compute(request));

    private SignatureHelp? Compute(SignatureHelpParams request)
    {
        var document = _documents.TryGet(request.TextDocument.Uri);
        if (document is null or { IsManifest: true }
            || document.LastGood is not { Compiled: { } compiled }
            || CompletionContext.CallAt(document.Positions.NormalizedText, document.Positions.ToOffset(request.Position)) is not { } call
            || document.NearestInLastGood(call.Open) is not { } offset)
        {
            return null;
        }

        var written = new NyxCompiler.SignatureHelp.Written(
            call.Positional,
            Microsoft.FSharp.Collections.ListModule.OfSeq(call.Named),
            call.Current is null ? Microsoft.FSharp.Core.FSharpOption<string>.None : Microsoft.FSharp.Core.FSharpOption<string>.Some(call.Current),
            call.Piped);
        if (NyxCompiler.SignatureHelp.at(_settings.TypeNotation, compiled, offset, call.Callee, written)?.Value is not { } signature)
        {
            return null;
        }

        return new SignatureHelp
        {
            Signatures = new Container<SignatureInformation>(new SignatureInformation
            {
                Label = signature.Label,
                Documentation = signature.Documentation?.Value is { } documentation
                    ? new StringOrMarkupContent(new MarkupContent { Kind = MarkupKind.Markdown, Value = documentation })
                    : null,
                Parameters = new Container<ParameterInformation>(signature.Parameters.Select(span => new ParameterInformation
                {
                    Label = new ParameterInformationLabel((span.Item1, span.Item2))
                })),
                ActiveParameter = signature.Active?.Value
            }),
            ActiveSignature = 0,
            ActiveParameter = signature.Active?.Value
        };
    }

    protected override SignatureHelpRegistrationOptions CreateRegistrationOptions(SignatureHelpCapability capability, ClientCapabilities clientCapabilities) =>
        new()
        {
            DocumentSelector = TextDocumentSyncHandler.Selector,
            TriggerCharacters = new Container<string>("(", ","),
            RetriggerCharacters = new Container<string>(",")
        };
}