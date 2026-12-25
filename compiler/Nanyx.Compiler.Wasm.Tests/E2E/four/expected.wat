(module
  (global $script/main:main__built (mut i32) (i32.const 0))
  (global $script/main:main__value (mut i64) (i64.const 0))

  (func $script/main:classify (param $x_i64 i64) (result i64)
    local.get $x_i64
      i64.const 0
      i64.eq
    (if (result i64)
      (then
        i64.const 0
      )
      (else
        local.get $x_i64
      i64.const 1
      i64.eq
    (if (result i64)
      (then
        i64.const 10
      )
      (else
        local.get $x_i64
      i64.const 2
      i64.eq
    (if (result i64)
      (then
        i64.const 20
      )
      (else
        i64.const 99
      )
    )
      )
    )
      )
    )
  )
  (export "classify" (func $script/main:classify))

  (func $script/main:main__build (result i64)
    i64.const 20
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
