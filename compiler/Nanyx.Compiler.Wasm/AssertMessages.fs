/// What the message of a failed `assert(a == b)` needs from the WebAssembly runtime (see `CoreIrLower`'s `Assert`): the
/// line with a caret under the first character in which what came back differs from what was expected, and the call
/// that gives the runtime both values as data, as a crash's message is given it (see `CodeGen.CrashReport`).
module internal Transpiler.Wasm.AssertMessages

open NyxCompiler

/// The helper that writes the caret line: `expected actual -> line`.
let caret = "__nanyx_assert_caret"

/// The helper that gives the runtime what was expected and what came back, before an `assert(a == b)` crashes:
/// `expected actual -> ()`. It does nothing but in a module the runtime runs (see `reportingCompared`).
let compared = "__nanyx_assert_compared"

/// How far the values start along their lines: after `  expected: ` and `  actual:   `.
let labelWidth = 12

/// The two lines that show what was expected and what came back, each label as wide as `labelWidth`.
let expectedLabel = "  expected: "

let actualLabel = "  actual:   "

/// The runtime's `nanyx:crash` `compared`, given the address and the length of the bytes of each value, as `dbg` prints
/// it: what was expected, then what came back.
let comparedImport: Extern =
    { Module = "nanyx:crash"
      Name = "compared"
      Parameters = [ ExternValue.I32; ExternValue.I32; ExternValue.I32; ExternValue.I32 ]
      Result = None }

/// `compared` where nothing hears of it.
let silentCompared = [ $"(func ${compared} (param $expected i32) (param $actual i32))" ]

/// `compared` that calls `import`, the runtime's `comparedImport`, with each string's address and length, which
/// `stringLength` gives.
let reportingCompared (import: string) (stringLength: string) =
    [ $"(func ${compared} (param $expected i32) (param $actual i32)"
      "  local.get $expected"
      "  local.get $expected"
      $"  call ${stringLength}"
      "  local.get $actual"
      "  local.get $actual"
      $"  call ${stringLength}"
      $"  call ${import}"
      ")" ]

/// The helper `caret`: a new string of spaces and a `^`, which, under the line of what came back, marks the first
/// character in which it differs from what was expected, or the end of the shorter, counted in characters, not bytes,
/// past `labelWidth`. It borrows both strings, as every helper does. `stringLength` gives a string's length, and
/// `stringAlloc` makes one of a length.
let helper (stringLength: string) (stringAlloc: string) =
    [ $"(func ${caret} (param $expected i32) (param $actual i32) (result i32)"
      "  (local $shorter i32)"
      "  (local $at i32)"
      "  (local $column i32)"
      "  (local $i i32)"
      "  (local $line i32)"
      "  local.get $expected"
      $"  call ${stringLength}"
      "  local.tee $shorter"
      "  local.get $actual"
      $"  call ${stringLength}"
      "  local.tee $at"
      "  local.get $shorter"
      "  local.get $at"
      "  i32.lt_u"
      "  select"
      "  local.set $shorter"
      "  i32.const 0"
      "  local.set $at"
      // The first byte in which they differ.
      "  block $differs"
      "    loop $same"
      "      local.get $at"
      "      local.get $shorter"
      "      i32.ge_u"
      "      br_if $differs"
      "      local.get $expected"
      "      local.get $at"
      "      i32.add"
      "      i32.load8_u"
      "      local.get $actual"
      "      local.get $at"
      "      i32.add"
      "      i32.load8_u"
      "      i32.ne"
      "      br_if $differs"
      "      local.get $at"
      "      i32.const 1"
      "      i32.add"
      "      local.set $at"
      "      br $same"
      "    end"
      "  end"
      // The characters before it: each byte but those that continue a character, 10xxxxxx.
      $"  i32.const {labelWidth}"
      "  local.set $column"
      "  block $counted"
      "    loop $count"
      "      local.get $i"
      "      local.get $at"
      "      i32.ge_u"
      "      br_if $counted"
      "      local.get $actual"
      "      local.get $i"
      "      i32.add"
      "      i32.load8_u"
      "      i32.const 192"
      "      i32.and"
      "      i32.const 128"
      "      i32.ne"
      "      local.get $column"
      "      i32.add"
      "      local.set $column"
      "      local.get $i"
      "      i32.const 1"
      "      i32.add"
      "      local.set $i"
      "      br $count"
      "    end"
      "  end"
      "  local.get $column"
      "  i32.const 1"
      "  i32.add"
      $"  call ${stringAlloc}"
      "  local.tee $line"
      "  i32.const 32"
      "  local.get $column"
      "  memory.fill"
      "  local.get $line"
      "  local.get $column"
      "  i32.add"
      "  i32.const 94"
      "  i32.store8"
      "  local.get $line"
      ")" ]
