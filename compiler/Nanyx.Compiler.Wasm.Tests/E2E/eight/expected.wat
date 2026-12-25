(module
  (func $__nanyx_int_add (param $a i64) (param $b i64) (result i64)
    (local $r i64)
    local.get $a
    local.get $b
    i64.add
    local.set $r
    local.get $a
    local.get $r
    i64.xor
    local.get $b
    local.get $r
    i64.xor
    i64.and
    i64.const 0
    i64.lt_s
    if
      i64.const -9223372036854775808
      i64.const -1
      i64.div_s
      drop
    end
    local.get $r
  )
  (func $__nanyx_int_sub (param $a i64) (param $b i64) (result i64)
    (local $r i64)
    local.get $a
    local.get $b
    i64.sub
    local.set $r
    local.get $a
    local.get $b
    i64.xor
    local.get $a
    local.get $r
    i64.xor
    i64.and
    i64.const 0
    i64.lt_s
    if
      i64.const -9223372036854775808
      i64.const -1
      i64.div_s
      drop
    end
    local.get $r
  )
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

  (func $script/main:factorial (param $n_i64 i64) (result i64) (local $__checked_0 i64) (local $__checked_left_1 i64) (local $__checked_right_2 i64)
    local.get $n_i64
    i64.const 1
    i64.le_s
    (if (result i64)
      (then
        i64.const 1
      )
      (else
        local.get $n_i64
    local.get $n_i64
    i64.const 1
    i64.sub
    local.tee $__checked_0
    local.get $n_i64
    i64.gt_s
    if
    local.get $n_i64
    i64.const 1
    call $__nanyx_int_sub
    drop
    end
    local.get $__checked_0
    call $script/main:factorial
    local.set $__checked_right_2
    local.tee $__checked_left_1
    local.get $__checked_right_2
    i64.mul
    local.set $__checked_0
    local.get $__checked_left_1
    i64.const 2147483648
    i64.add
    local.get $__checked_right_2
    i64.const 2147483648
    i64.add
    i64.or
    i64.const 4294967295
    i64.gt_u
    if
    local.get $__checked_left_1
    local.get $__checked_right_2
    call $__nanyx_int_mul
    drop
    end
    local.get $__checked_0
      )
    )
  )
  (export "factorial" (func $script/main:factorial))

  (func $script/main:fib (param $n_i64 i64) (result i64) (local $__checked_0 i64) (local $__checked_left_1 i64) (local $__checked_right_2 i64)
    local.get $n_i64
    i64.const 1
    i64.le_s
    (if (result i64)
      (then
        local.get $n_i64
      )
      (else
        local.get $n_i64
    i64.const 1
    i64.sub
    local.tee $__checked_0
    local.get $n_i64
    i64.gt_s
    if
    local.get $n_i64
    i64.const 1
    call $__nanyx_int_sub
    drop
    end
    local.get $__checked_0
    call $script/main:fib
    local.get $n_i64
    i64.const 2
    i64.sub
    local.tee $__checked_0
    local.get $n_i64
    i64.gt_s
    if
    local.get $n_i64
    i64.const 2
    call $__nanyx_int_sub
    drop
    end
    local.get $__checked_0
    call $script/main:fib
    local.set $__checked_right_2
    local.tee $__checked_left_1
    local.get $__checked_right_2
    i64.add
    local.set $__checked_0
    local.get $__checked_left_1
    local.get $__checked_0
    i64.xor
    local.get $__checked_0
    local.get $__checked_right_2
    i64.xor
    i64.and
    i64.const 0
    i64.lt_s
    if
    local.get $__checked_left_1
    local.get $__checked_right_2
    call $__nanyx_int_add
    drop
    end
    local.get $__checked_0
      )
    )
  )
  (export "fib" (func $script/main:fib))

  (func $script/main:main (result i64) (local $f5_i64 i64) (local $__checked_left_0 i64) (local $__checked_right_1 i64) (local $__checked_2 i64)
    i64.const 5
    call $script/main:factorial
    i64.const 10
    call $script/main:fib
    local.set $__checked_right_1
    local.tee $__checked_left_0
    local.get $__checked_right_1
    i64.add
    local.set $__checked_2
    local.get $__checked_left_0
    local.get $__checked_2
    i64.xor
    local.get $__checked_2
    local.get $__checked_right_1
    i64.xor
    i64.and
    i64.const 0
    i64.lt_s
    if
    local.get $__checked_left_0
    local.get $__checked_right_1
    call $__nanyx_int_add
    drop
    end
    local.get $__checked_2
  )
  (export "main" (func $script/main:main))
)
