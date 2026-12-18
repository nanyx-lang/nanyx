(module
  (func $boolToInt (param $b i32) (result i64)
    local.get $b
    (if (result i64)
      (then
        i64.const 1
      )
      (else
        i64.const 0
      )
    )
  )
  (export "boolToInt" (func $boolToInt))

  (func $main (result i64)
    i64.const 1369
  )
  (export "main" (func $main))
)
