/// The code of `nanyx test --coverage`'s points (see `Coverage`): a module whose code records points sets aside a block
/// of its memory, a byte for each point, after its static data and below its heap, where nothing else writes, so it starts
/// zeroed in every instance. A point that runs stores 1 to its byte, and its number to a global, the last point that ran,
/// which tells where a test that ran out of time was. Neither calls the runtime. The module exports the block's address,
/// its size and that global, so that the test runner reads them once a test ends, however it ended (see the runtime's
/// `WasmTester`, which names the exports again, since it doesn't reference the backend).
module Transpiler.Wasm.CoverageMarks

/// The global that holds the address of the coverage block.
let block = "__nanyx_coverage"

/// The global that holds the number of the last point that ran, -1 before any has.
let lastPoint = "__nanyx_last_point"

/// The names the module exports the coverage block's address, its size and the last point under.
module Exports =
    let block = "nanyx_coverage"
    let size = "nanyx_coverage_size"
    let lastPoint = "nanyx_last_point"

/// The code of the point numbered `point`: 1 stored to its byte, and its number made the last point. It gives `()`, as a
/// probe does.
let mark (point: int) : string =
    String.concat "\n    " [ $"global.get ${block}"; "i32.const 1"; $"i32.store8 offset={point}"; $"i32.const {point}"; $"global.set ${lastPoint}" ]

/// The globals and exports of a module whose coverage block of `size` bytes is at `address`; none when no point is
/// recorded, as in a module not built for coverage.
let declarations (address: int) (size: int) : string list =
    if size = 0 then
        []
    else
        [ $"  (global ${block} i32 (i32.const {address}))"
          $"  (global ${lastPoint} (mut i32) (i32.const -1))"
          $"  (global $__nanyx_coverage_size i32 (i32.const {size}))"
          $"""  (export "{Exports.block}" (global ${block}))"""
          $"""  (export "{Exports.size}" (global $__nanyx_coverage_size))"""
          $"""  (export "{Exports.lastPoint}" (global ${lastPoint}))""" ]
