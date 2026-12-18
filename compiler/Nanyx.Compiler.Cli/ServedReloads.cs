using Nanyx.Runtime;

/// <summary>
/// What <c>nanyx run --watch</c> shares with the runs it makes of a served program (see <see cref="CliCommands.RunWatching"/>):
/// the build the server is serving, while it serves, which a later run's build is swapped in for in place of a restart,
/// and what to do once one has been (build the server's client again).
/// </summary>
internal sealed class ServedReloads
{
    /// <summary>The build the server serves, while it serves (see <c>WasmServer.serve</c>).</summary>
    public ServedProgram? Serving { get; set; }

    /// <summary>What to do once a build has been swapped in: build the server's client again, if it has one.</summary>
    public Action? Reloaded { get; set; }
}
