#!/usr/bin/env bash
# cache.sh <puckc>: whether what `check` caches of blocks that passed notices edits of what they follow from. Three small
# modules pass; then each edit of one that the tests of another reach has to fail, and pass again once it is put back.
set -u; cd "$(git rev-parse --show-toplevel)" || exit 1; [ $# = 1 ] || { sed -n 2,3p "$0"; exit 1; }
puckc=$1; work=out/measuring/cache; rm -rf "$work"; mkdir -p "$work/now"; wrong=0
cat > "$work/now/deep.puck" <<'P'
module Deep
export const step: u32 = 3
const rows: [u32; 4] = [1, 2, 3, 4]
export struct Pair { first: u32 = 5 second: u32 = 6 }
export enum Way: u8 { up = 1 down = 2 }
export fn row(at: u32 in 0..4) -> u32 { return rows[at] }
export fn twice(n: u32 in 0..100) -> u32 in 0..=200 { return n * 2 }
export fn most(a: T, b: T) -> T where T in unsigned { return if a < b then b else a }
export fn many(n: u32 in 0..8) -> u32 {
  var made: u32 in 0..=16 = 0
  for k in 0..8u32 { if k < n { made = min(made + 2, 16) } }
  return made
}
identity(n: u32 in 0..8) { many(n = n) => n * 2 }
P
cat > "$work/now/mid.puck" <<'P'
module Mid
import Deep
export fn of(n: u32 in 0..50) -> u32 { return Deep.twice(n = n) + Deep.step }
export fn way() -> u32 { return u32(u8(Deep.Way.down)) }
P
cat > "$work/now/top.puck" <<'P'
module Top
import Deep
import Mid
fn own() -> u32 { return 1 }
example { own() == 1 }
example { Mid.of(n = 4) == 11 }
example { Deep.row(at = 2) == 3 }
example {
  let p = Deep.Pair()
  p.second == 6
}
example { Mid.way() == 2 }
example { Deep.most(a = 3u32, b = 9u32) == 9 }
property(n: u32 in 0..50) { Mid.of(n = n) == 2 * n + 3 }
example { Deep.many(n = 3) == 6 }
P
cp -r "$work/now" "$work/was"
check(){ local want=$1; "$puckc" check "$work/now" --cache-report --cache-at "$work/store" > "$work/said.txt" 2>&1; local code=$?
  local as="as it should"; [ $code = "$want" ] || { as="WRONG"; wrong=1; }; echo "$2: exit $code, $as. $(grep -m1 -oE '^blocks: .* tried' "$work/said.txt")"; }
edit(){ sed -i "$2" "$work/now/deep.puck"; cmp -s "$work/now/deep.puck" "$work/was/deep.puck" && { echo "$3: nothing changed, WRONG"; wrong=1; }
  check "$1" "$3"; cp "$work/was/deep.puck" "$work/now/"; check 0 "  put back"; }
check 0 "first"; check 0 "again"
edit 1 's/step: u32 = 3/step: u32 = 4/' "a constant two modules away"
edit 1 's/\[1, 2, 3, 4\]/[1, 2, 7, 4]/' "a row of a table"
edit 1 's/second: u32 = 6/second: u32 = 8/' "the default of a member"
edit 1 's/down = 2/down = 3/' "the number of a variant"
edit 1 's/a < b then b else a/a < b then a else b/' "a function for several types"
edit 1 's/return n \* 2/return n * 2 + (if n == 49 then 1 else 0)/' "wrong for one input"
edit 1 's/=> n \* 2/=> n * 3/' "a line with => that does not hold"
edit 0 's/^module Deep/\/\/ A comment.\nmodule Deep/' "only a comment"
exit $wrong
