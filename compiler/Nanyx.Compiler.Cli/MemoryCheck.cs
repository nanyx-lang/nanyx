/// <summary>What <c>nanyx run</c> checks of the program's memory as it runs.</summary>
internal enum MemoryCheck
{
    /// <summary>Nothing: the program is compiled with the allocator that counts nothing.</summary>
    Off,

    /// <summary><c>--check-memory</c>: stop at a block freed twice or an object used after it was freed, and fail if
    /// anything is left on the heap at the end.</summary>
    Check,

    /// <summary><c>--memory</c>: the checks of <see cref="Check"/>, and the report of <see cref="MemoryReport"/> once the
    /// program has stopped.</summary>
    Report
}
