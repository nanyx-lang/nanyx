using Microsoft.FSharp.Collections;
using Microsoft.FSharp.Core;
using NyxCompiler;

/// <summary>
/// The linters' reports of a test build that put their runs off (see <c>Linters.puttingOff</c>), for
/// <c>nanyx test --watch</c>: the linters run beside the tests, and what they say is written after the tests' results,
/// so that a run's results don't wait for them.
/// </summary>
internal sealed class LaterLints
{
    private Task<FSharpList<Diagnostic>>? _running;

    /// <summary>Starts <paramref name="lints"/>, the linters' runs a build put off.</summary>
    internal void Start(FSharpFunc<Unit, FSharpList<Diagnostic>> lints) => _running = Task.Run(() => lints.Invoke(null!));

    /// <summary>What the linters said, once they have: none from a run that built nothing.</summary>
    internal FSharpList<Diagnostic> Reports() => _running?.Result ?? FSharpList<Diagnostic>.Empty;
}
