(module
  (import "wasi_snapshot_preview1" "fd_write" (func $fd_write (param i32 i32 i32 i32) (result i32)))
  (memory 1)
  (export "memory" (memory 0))

  (func $__nanyx_string_length (param $s i32) (result i32)
    local.get $s
    i32.const 4
    i32.sub
    i32.load
  )
  (func $__nanyx_write_stderr (param $s i32)
    i32.const 0
    local.get $s
    i32.store
    i32.const 4
    local.get $s
    call $__nanyx_string_length
    i32.store
    i32.const 2
    i32.const 0
    i32.const 1
    i32.const 8
    call $fd_write
    drop
  )
  (func $__nanyx_crashed (param $message i32)
    unreachable
  )
  (func $__nanyx_deferred)

  (data (i32.const 256) "\00\00\00\00R\00\00\0012:27: error NYX0201: Type mismatch: 'bool' vs 'int' (deferred from compile time)\0a\00\00")

  (func $script/main:inRange (param $x_i64 i64) (param $lo_i64 i64) (param $hi_i64 i64) (result i32)
    local.get $x_i64
    local.get $lo_i64
    i64.ge_s
    local.get $x_i64
    local.get $hi_i64
    i64.le_s
    i32.and
  )
  (export "inRange" (func $script/main:inRange))

  (func $script/main:check (param $a i32) (param $b i32) (result i64)
    local.get $a
    local.get $b
    i32.or
    (if (result i64)
      (then
        i64.const 1
      )
      (else
        i64.const 0
      )
    )
  )
  (export "check" (func $script/main:check))

  (func $script/main:main (result i64)
    i32.const 264
    call $__nanyx_write_stderr
    call $__nanyx_deferred
    i32.const 264
    call $__nanyx_crashed
    unreachable
    i32.const 1
    i32.and
    (if (result i64)
      (then
        i64.const 42
      )
      (else
        i64.const 0
      )
    )
  )
  (export "main" (func $script/main:main))
)
