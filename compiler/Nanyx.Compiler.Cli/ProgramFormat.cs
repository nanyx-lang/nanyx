/// <summary>The form <c>nanyx build</c> and <c>nanyx wasm</c> write a program in.</summary>
enum ProgramFormat
{
    /// <summary>The binary format, <c>.wasm</c>, which browsers and other embedders load.</summary>
    Binary,

    /// <summary>WebAssembly text, <c>.wat</c>, for reading.</summary>
    Text,

    /// <summary>
    /// The compiler's core IR, <c>.ir</c>, as it is just before it is emitted: for working on the compiler, from
    /// <c>nanyx wasm --ir</c> in a debug build.
    /// </summary>
    CoreIr
}
