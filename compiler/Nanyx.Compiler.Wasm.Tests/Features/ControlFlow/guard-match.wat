(module
  (global $script/M:main__built (mut i32) (i32.const 0))
  (global $script/M:main__value (mut i64) (i64.const 0))

  (func $script/M:g (param $x_i64 i64) (result i64) (local $__guard_i64 i64)
    local.get $x_i64
    i64.const 5
    i64.gt_s
    (if (result i64)
      (then
        i64.const 1
      )
      (else
        i64.const 0
      )
    )
  )
  (export "g" (func $script/M:g))

  (func $script/M:main__build (result i64) (local $x__in1_i64 i64) (local $__guard__in1_i64 i64)
    i64.const 7
    i64.const 5
    i64.gt_s
    (if (result i64)
      (then
        i64.const 1
      )
      (else
        i64.const 0
      )
    )
  )

  (func $script/M:main (result i64)
    global.get $script/M:main__built
    i32.eqz
    if
      call $script/M:main__build
      global.set $script/M:main__value
      i32.const 1
      global.set $script/M:main__built
    end
    global.get $script/M:main__value
  )
  (export "main" (func $script/M:main))
)
