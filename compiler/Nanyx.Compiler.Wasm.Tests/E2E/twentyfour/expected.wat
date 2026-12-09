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

  (data (i32.const 256) "\00\00\00\00\0e\00\00\00Hello, World!\0a\00\00")

  (func $__nanyx_start (local $__inlined12__in1__in4 i32) (local $__inlined16__in1__in4 i32) (local $__inlined20__in1__in4 i32) (local $__inlined24__in1__in4 i32) (local $__inlined29__in1 i32)
    i32.const 280
    i32.const 12
    i32.add
    local.set $__inlined12__in1__in4
    local.get $__inlined12__in1__in4
    i32.const 264
    i32.store
    i32.const 0
    drop
    i32.const 280
    i32.const 16
    i32.add
    local.set $__inlined16__in1__in4
    local.get $__inlined16__in1__in4
    i32.const 264
    call $__nanyx_string_length
    i32.store
    i32.const 0
    drop
    i32.const 280
    i32.const 12
    i32.add
    local.set $__inlined20__in1__in4
    i32.const 1
    local.get $__inlined20__in1__in4
    i32.const 1
    i32.const 280
    i32.const 20
    i32.add
    call $fd_write
    local.set $__inlined24__in1__in4
    i32.const 264
    drop
    i32.const 0
    local.set $__inlined29__in1
    i32.const 0
    drop
  )

  (start $__nanyx_start)
)
