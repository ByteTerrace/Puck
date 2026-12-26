# A worked module

A round trip can hide a mistake shared by both functions. Write it as an
[`identity`](../../../../spec/lang.md#what-is-the-same) with a second way
behind `via`. With `=>` the compiler takes the right side for the left one in every
caller, but only where it can [prove the line or try every
input](../../../../spec/lang.md#what-the-arrow-changes), and refuses it otherwise.
Here the first
[property](../../../../spec/lang.md#documentation) uses the
remainder to specify rounding independently of the implementation. The second
also describes when alignment must fail.

```puck
/// Small integer and box helpers.
module Sample

/// Axis-aligned box over two or three lanes.
export struct Box { least: fixed64xN greatest: fixed64xN } where N in 2..=3

/// Returns `a / b` rounded up toward positive infinity.
export fn ceil_divide(a: T in 0.., b: T in 1..) -> T in 0..=a where T in integer {
  if a == 0 { return 0 }
  let before = (a - 1) / b
  return before + 1
}

property(a: T in 0.., b: T in 1..) {
  ceil_divide(a = a, b = b) == wrap(a / b + (if a % b == 0 then 0 else 1))
}

example { ceil_divide(a = 7u32, b = 3) == 3 }

workload(a: u64 in 0..1048576) { ceil_divide(a = a, b = 64) }

/// Returns `x` aligned up to a multiple of `to`, or `none` on overflow.
export fn align_up(x: T, to: T in 1..) -> T? where T in unsigned {
  let past = x % to
  if past == 0 { return x }
  let up: T = x + (to - past) else { return none }
  return up
}

property(x: T, to: T in 1..) {
  let down = x - x % to
  let up = align_up(x = x, to = to) else { return down != x and wrap(~T(0) - down) < to }
  up % to == 0 and up >= x and wrap(up - x) < to
}

/// Clamps `point` to `of` across two or three lanes.
export fn nearest(of: Box(N), point: fixed64xN) -> fixed64xN where N in 2..=3 {
  return max(of.least, min(point, of.greatest))
}
```
