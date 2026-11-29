#!/usr/bin/env bash
# Times how long the nanyx binary given takes to compile hello world and examples/shop.nyx to WebAssembly, and writes
# the times as a Markdown table to standard output and as CSV to the file given. Cold is a whole `nanyx wasm` process,
# start-up included, as a user waits for it; warm is a compile in a process that has compiled it already
# (`nanyx compile-times`). Each is the median of 11 runs. Used by the Timing workflow (.github/workflows/timing.yml).
set -euo pipefail

nanyx=$(realpath "$1")
csv=$2
runs=11
repository=$(cd "$(dirname "$0")/../.." && pwd)
work=$(mktemp -d)
mkdir -p "$(dirname "$csv")"
printf 'println("Hello, Nanyx!")\n' > "$work/hello.nyx"

median() { sort -n | awk '{ v[NR] = $1 } END { print (NR % 2) ? v[(NR + 1) / 2] : (v[NR / 2] + v[NR / 2 + 1]) / 2 }'; }

cold() {
  for _ in $(seq "$runs"); do
    start=$(date +%s%N)
    "$nanyx" wasm "$1" -o "$work/out.wasm" > /dev/null
    echo $(( ($(date +%s%N) - start) / 1000000 ))
  done | median
}

echo "case,cold_ms,warm_check_ms,warm_emit_ms,warm_ms" > "$csv"
echo "### Compile times"
echo
echo "Medians of $runs runs, in milliseconds. Cold is a whole \`nanyx wasm\` process; warm is a compile in a process that has compiled the script already."
echo
echo "| Script | Cold | Warm | Warm check | Warm emit |"
echo "|---|---:|---:|---:|---:|"
for script in "$work/hello.nyx" "$repository/examples/shop.nyx"; do
  name=$(basename "$script" .nyx)
  # Once first, so the shipped packages are seeded into the cache before anything is timed.
  "$nanyx" wasm "$script" -o "$work/out.wasm" > /dev/null
  cold_ms=$(cold "$script")
  read -r _ check emit warm < <("$nanyx" compile-times "$script" --runs "$runs" | grep '^median')
  echo "$name,$cold_ms,$check,$emit,$warm" >> "$csv"
  echo "| $name | $cold_ms | $warm | $check | $emit |"
done
