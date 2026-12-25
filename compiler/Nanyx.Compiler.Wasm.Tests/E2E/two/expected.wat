(module
  (func $__nanyx_int_mul (param $a i64) (param $b i64) (result i64)
    (local $r i64)
    local.get $a
    local.get $b
    i64.mul
    local.set $r
    local.get $a
    i64.eqz
    if (result i32)
      i32.const 0
    else
      local.get $r
      local.get $a
      i64.div_s
      local.get $b
      i64.ne
    end
    if
      i64.const -9223372036854775808
      i64.const -1
      i64.div_s
      drop
    end
    local.get $r
  )

  (global $script/main:main__built (mut i32) (i32.const 0))
  (global $script/main:main__value (mut i64) (i64.const 0))

  (func $script/main:double (param $x_i64 i64) (result i64) (local $__checked_0 i64)
    local.get $x_i64
    i64.const 2
    i64.mul
    local.set $__checked_0
    local.get $x_i64
    i64.const 4611686018427387903
    i64.add
    i64.const 9223372036854775806
    i64.gt_u
    if
    local.get $x_i64
    i64.const 2
    call $__nanyx_int_mul
    drop
    end
    local.get $__checked_0
  )
  (export "double" (func $script/main:double))

  (func $script/main:main__build (result i64)
    i64.const 10
  )

  (func $script/main:main (result i64)
    global.get $script/main:main__built
    i32.eqz
    if
      call $script/main:main__build
      global.set $script/main:main__value
      i32.const 1
      global.set $script/main:main__built
    end
    global.get $script/main:main__value
  )
  (export "main" (func $script/main:main))
)
