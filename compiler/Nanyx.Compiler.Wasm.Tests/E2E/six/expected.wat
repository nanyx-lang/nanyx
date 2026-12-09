(module
  (func $__nanyx_int_mod (param $a i64) (param $b i64) (result i64)
    (local $r i64)
    local.get $a
    local.get $b
    i64.rem_s
    local.set $r
    local.get $r
    i64.const 0
    i64.ne
    local.get $r
    local.get $b
    i64.xor
    i64.const 0
    i64.lt_s
    i32.and
    if (result i64)
      local.get $r
      local.get $b
      i64.add
    else
      local.get $r
    end
  )

  (func $isEven (param $n_i64 i64) (result i32)
    local.get $n_i64
    i64.const 2
    call $__nanyx_int_mod
    i64.const 0
    i64.eq
  )
  (export "isEven" (func $isEven))

  (func $fizzbuzz (param $n_i64 i64) (result i64) (local $mod3_i64 i64) (local $mod5_i64 i64)
    local.get $n_i64
    i64.const 3
    call $__nanyx_int_mod
    local.set $mod3_i64
    local.get $n_i64
    i64.const 5
    call $__nanyx_int_mod
    local.set $mod5_i64
    local.get $mod3_i64
      i64.const 0
      i64.eq
      local.get $mod5_i64
      i64.const 0
      i64.eq
      i32.and
    (if (result i64)
      (then
        i64.const 15
      )
      (else
        local.get $mod3_i64
      i64.const 0
      i64.eq
      i32.const 1
      i32.and
    (if (result i64)
      (then
        i64.const 3
      )
      (else
        i32.const 1
      local.get $mod5_i64
      i64.const 0
      i64.eq
      i32.and
    (if (result i64)
      (then
        i64.const 5
      )
      (else
        i32.const 1
      i32.const 1
      i32.and
    (if (result i64)
      (then
        local.get $n_i64
      )
      (else
        unreachable
      )
    )
      )
    )
      )
    )
      )
    )
  )
  (export "fizzbuzz" (func $fizzbuzz))

  (func $main (result i64)
    i64.const 30
  )
  (export "main" (func $main))
)
