/// <summary>
/// What <c>nanyx test --watch</c> keeps of its tests from one run to the next, to run after a change only the tests the
/// change reaches. The backend stamps each test of a build with the last build that changed a function the test can
/// reach (see <c>Transpiler.Wasm.TestChanges</c>), so a test that passed with the stamp it has now would run what it
/// ran then, and is left out. A test that didn't pass runs again, so that each run's report has every failure; so does
/// a test marked <c>@test(#io)</c>, whose result can change with what is outside the program.
/// </summary>
internal sealed class WatchedTests
{
    private readonly Dictionary<(string Program, string Test), (long Stamp, bool Passed)> _ran = [];

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, WatchedTests> _served = new();

    /// <summary>
    /// What the compile server keeps of the tests of the plain runs it is asked for under <paramref name="key"/>, a
    /// path and the options a build is made with: the server keeps its builds as a watch does, so a plain
    /// <c>nanyx test</c> it runs after an edit runs the tests the edit reaches, as a watch's run does.
    /// </summary>
    public static WatchedTests Served(string key) => _served.GetOrAdd(key, _ => new WatchedTests());

    /// <summary>Whether <paramref name="test"/> of <paramref name="program"/>, whose stamp is now <paramref name="stamp"/>, has anything new to say.</summary>
    public bool Due(string program, string test, long stamp, bool io) =>
        io || !_ran.TryGetValue((program, test), out var ran) || ran.Stamp != stamp || !ran.Passed;

    /// <summary>Keeps that <paramref name="test"/> of <paramref name="program"/> ran to its end with <paramref name="stamp"/>.</summary>
    public void Ran(string program, string test, long stamp, bool passed) => _ran[(program, test)] = (stamp, passed);
}
