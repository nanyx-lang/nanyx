(module
  (global $script/M:main__built (mut i32) (i32.const 0))
  (global $script/M:main__value (mut i64) (i64.const 0))

  (func $script/M:choose#int (param $flag i32) (param $a_i64 i64) (param $b_i64 i64) (result i64)
    local.get $flag
    (if (result i64)
      (then
        local.get $a_i64
      )
      (else
        local.get $b_i64
      )
    )
  )

  (func $script/M:main__build (result i64)
    i64.const 10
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
