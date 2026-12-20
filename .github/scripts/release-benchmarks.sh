#!/usr/bin/env bash
# Times a released nanyx on fixed programs, and writes the times as CSV rows to the file given and as a Markdown table
# to standard output. Used by the Release timing workflow (.github/workflows/release-timing.yml), for each release in
# turn on one runner; see docs/src/content/deep-dives/releases.md, "Release timing".
#
#   release-benchmarks.sh <nanyx> <version> <sources> <csv>
#
# <sources> is a checkout of the release's own tag: the programs are that release's copy of examples/shop.nyx and
# examples/thaw, since the language changes from one release to the next and an older release can't read today's. Each
# row says how many lines its program has, so that a change in a program shows. thaw-10k is thaw with game.nyx copied
# into more modules until the package is 10,000 lines or more.
#
# Three small cases track what every command costs whatever the program: `nanyx hello` (the median of five runs, mode
# cold), and check of a one-line script and of a package of four files (main imports a and b, which import c), which
# this script writes and which the release's `nanyx new` makes the manifest of.
#
# The commands are check and build (`wasm` for a script), and test for a package, each timed in three ways, the median of
# five runs each:
#   cold    a new process, with nothing kept from the last command (the package cache's .runs and the out directory
#           are deleted first), so the whole program is compiled;
#   kept    a new process, after the same command with nothing changed, which a release that keeps runs answers from
#           what it kept;
#   server  through the compile server, after a one-line edit to the program, as a command run in a terminal while
#           working is; only a release with `nanyx server`.
# A command a release can't run gives no row, and the table says it failed.
set -uo pipefail

nanyx=$(realpath "$1")
version=$2
sources=$(realpath "$3")
csv=$4
runs=5
work=$(mktemp -d)
# The package cache the workflow gave this release, or one of this run's own.
export NANYX_PACKAGES="${NANYX_PACKAGES:-$work/packages}"
export NANYX_SERVER=0
mkdir -p "$(dirname "$csv")"
touch "$csv"

median() { sort -n | awk '{ v[NR] = $1 } END { if (NR) print (NR % 2) ? v[(NR + 1) / 2] : int((v[NR / 2] + v[NR / 2 + 1]) / 2) }'; }

# The milliseconds one run of nanyx takes with the arguments given, or nothing if it fails.
once() {
  local start
  start=$(date +%s%N)
  if "$nanyx" "$@" > "$work/output.txt" 2>&1; then
    echo $(( ($(date +%s%N) - start) / 1000000 ))
  else
    echo "nanyx $* failed:" >&2
    tail -n 20 "$work/output.txt" >&2
    return 1
  fi
}

forget() { rm -rf "$NANYX_PACKAGES/.runs" "$1/out" "$1/.nanyx"; }

edit_count=0
edit() {
  edit_count=$((edit_count + 1))
  printf '\n-- An edit, %s\n' "$edit_count" >> "$1"
}

has_server=false
if "$nanyx" --help 2>&1 | grep -q '^ *server '; then has_server=true; fi

echo "### $version"
echo
echo "Medians of $runs runs, in milliseconds."
echo
echo "| Program | Lines | Command | Cold | Kept | Server |"
echo "|---|---:|---|---:|---:|---:|"

# Times one command on one program: <program name> <lines> <directory> <edited file> <command> <arguments...>
time_command() {
  local program=$1 lines=$2 directory=$3 edited=$4 command=$5
  shift 5
  local cold kept server ms i
  cd "$directory" || return
  # Once first, so that the shipped packages are seeded into the cache before anything is timed.
  if ! once "$@" > /dev/null; then
    echo "| $program | $lines | $command | failed | | |"
    return
  fi
  cold=$(for i in $(seq "$runs"); do forget "$directory"; once "$@" || break; done | median)
  kept=$(once "$@" > /dev/null && for i in $(seq "$runs"); do once "$@" || break; done | median)
  server=""
  if $has_server; then
    # A command run in a terminal uses the server; CI's environment and a pipe would keep it in its own process.
    server=$(
      export NANYX_SERVER=1
      unset CI GITHUB_ACTIONS
      # `server start` serves in its own process until it is stopped.
      setsid "$nanyx" server start < /dev/null > /dev/null 2>&1 &
      for i in $(seq 100); do
        "$nanyx" server status 2>/dev/null | grep -q -v 'No compile server' && break
        sleep 0.2
      done
      once "$@" > /dev/null
      for i in $(seq "$runs"); do edit "$edited"; once "$@" || break; done | median
      "$nanyx" server stop > /dev/null 2>&1
    )
  fi
  for mode in cold kept server; do
    ms=${!mode}
    [ -n "$ms" ] && echo "$version,$program,$lines,$command,$mode,$ms" >> "$csv"
  done
  echo "| $program | $lines | $command | ${cold:-failed} | ${kept:-failed} | ${server:-} |"
}

lines_of() { find "$@" -name '*.nyx' -print0 | xargs -0 cat | wc -l; }

# A command's fixed cost: hello world, a one-line script and a package of four small modules.
hello=$(once hello > /dev/null && for i in $(seq "$runs"); do once hello || break; done | median)
if [ -n "$hello" ]; then
  echo "$version,hello,,hello,cold,$hello" >> "$csv"
  echo "| hello | | hello | $hello | | |"
else
  echo "| hello | | hello | failed | | |"
fi

mkdir -p "$work/one-line"
printf 'println("Hello")\n' > "$work/one-line/hello.nyx"
time_command one-line 1 "$work/one-line" "$work/one-line/hello.nyx" check check hello.nyx

if (cd "$work" && "$nanyx" new four > /dev/null 2>&1) && [ -d "$work/four/src" ]; then
  printf 'module c\n\nexport def greeting: string = "Hello"\n' > "$work/four/src/c.nyx"
  printf 'module a\n\nimport c\n\nexport def first: string = greeting ++ ", "\n' > "$work/four/src/a.nyx"
  printf 'module b\n\nimport c\n\nexport def second: string = greeting ++ "!"\n' > "$work/four/src/b.nyx"
  printf 'module main\n\nimport (\n  a\n  b\n)\n\n@entry\ndef main = {\n  println(first ++ second)\n}\n' > "$work/four/src/main.nyx"
  time_command four "$(lines_of "$work/four/src")" "$work/four" "$work/four/src/main.nyx" check check
else
  echo "| four | | check | failed | | |"
fi

# A script: examples/shop.nyx.
if [ -f "$sources/examples/shop.nyx" ]; then
  mkdir -p "$work/shop"
  cp "$sources/examples/shop.nyx" "$work/shop/shop.nyx"
  lines=$(lines_of "$work/shop")
  time_command shop "$lines" "$work/shop" "$work/shop/shop.nyx" check check shop.nyx
  time_command shop "$lines" "$work/shop" "$work/shop/shop.nyx" build wasm shop.nyx -o shop.wasm
fi

# A package: examples/thaw, and the same made ten times bigger.
if [ -f "$sources/examples/thaw/src/game.nyx" ]; then
  cp -r "$sources/examples/thaw" "$work/thaw"
  cp -r "$sources/examples/thaw" "$work/thaw-10k"
  copy=2
  while [ "$(lines_of "$work/thaw-10k/src")" -lt 10000 ]; do
    sed "s/^module game\$/module game$copy/" "$work/thaw/src/game.nyx" > "$work/thaw-10k/src/game$copy.nyx"
    copy=$((copy + 1))
  done
  for program in thaw thaw-10k; do
    lines=$(lines_of "$work/$program/src")
    for command in check build test; do
      time_command "$program" "$lines" "$work/$program" "$work/$program/src/main.nyx" "$command" "$command"
    done
  done
fi

rm -rf "$work"
