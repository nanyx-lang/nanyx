(module
  (memory 1)
  (export "memory" (memory 0))

  (global $script/M:main__built (mut i32) (i32.const 0))
  (global $script/M:main__value (mut i64) (i64.const 0))

  (func $script/M:classify#tags_ (param $value i32) (result i64)
    local.get $value
    i32.const 3
    call $__nanyx_equals_tags_ok
    (if (result i64)
      (then
        i64.const 1
      )
      (else
        i64.const 0
      )
    )
  )

  (func $script/M:main__build (result i64) (local $value__in1 i32)
    i32.const 3
    i32.const 3
    call $__nanyx_equals_tags_ok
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

  (func $__nanyx_equals_tags_ok (param $a i32) (param $b i32) (result i32)
    ;; #ok
    local.get $a
    local.get $b
    i32.or
    i32.const 1
    i32.and
    if
      local.get $a
      local.get $b
      i32.eq
      return
    end
    local.get $a
    i32.load
    local.get $b
    i32.load
    i32.ne
    if
      i32.const 0
      return
    end
    i32.const 1
  )
)
