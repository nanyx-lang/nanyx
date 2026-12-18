(module
  (func $isPositive (param $x_i64 i64) (result i32)
    local.get $x_i64
    i64.const 0
    i64.gt_s
  )
  (export "isPositive" (func $isPositive))

  (func $main (result i64)
    i64.const 1
  )
  (export "main" (func $main))
)
