# Material for the two short cases

Give each writer this context and one task. Insert the assigned instructions just before the task.

## Context

Work only from this message. Use no tools or other readers. Return the complete revised excerpt
and nothing else. It will be reviewed as text. Keep the names and layout outside your change.

The project documents reasons and hazards that code cannot show. It keeps no change history in
the source. `///` documents modules, exports and their members. The index shows the first sentence
alone. Include units, rounding, special values, capacity, side effects and failure where callers
need them. `//` explains why a bound, ordering or workaround matters. In either kind, `[name]` links
an in-scope name. Backticks suppress linking. In `///`, mark names containing underscores with links
or backticks. All available source and evidence follow. Two library examples are

    /// Returns the element at [index], or `none` for a negative or out-of-range index. Index zero is the oldest.

    // Gregory's series for arctan(1/n) in radians. Each term adds at least two bits, as n is at least 2.

## Slots

Let a reservation use the last free slot. The stop signal travels on a separate wire.
Keep refusing empty requests. Test an exact fit and one extra item on the same tray.

    /// Reservations for a single tray. One slot stays free for the stop signal.
    module Trays

    /// Returns whether [count] items fit with room for the stop signal.
    export fn fits(count: u32, free: u32) -> bool {
      // An empty request would wake the loader without giving it work.
      return count > 0 and count < free
    }

    example {
      // With one slot left only the stop signal fits.
      not fits(count = 1, free = 1)
    }

## Ticks

Document this excerpt. Change no code.

One raw step of `unit64` is 2^-62 turns. Its range is −2 inclusive to 2 exclusive.
Ordinary addition saturates. `wrap` keeps the low bits, preserving orientation.
Integer division truncates toward zero and the remainder has the dividend's sign.
`clamp` here saturates to i64. A caller may set either field. Nearby entries read
“Returns one tick's displacement at the given velocity.” and “A signed remainder for each axis.”

    export struct AngularRate {
      step: unit64 = 0
      rest: i64 in -greatest(u32)..=greatest(u32) = 0
    }

    struct Share { whole: i64 rest: i64 in -greatest(u32)..=greatest(u32) }

    fn share(units: i64, hz: u32 in 1.., rest: i64 in -greatest(u32)..=greatest(u32)) -> Share {
      let total = units + i128(rest)
      return Share(whole = clamp(total / hz), rest = total % hz)
    }

    export fn step_angle(rate: AngularRate, per_second: unit64, hz: u32 in 1..) -> AngularRate {
      let s = share(units = raw(per_second), hz = hz, rest = rate.rest)
      return AngularRate(step = unit_from_raw(s.whole), rest = s.rest)
    }
