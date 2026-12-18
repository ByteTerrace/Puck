# Structured control flow for the back ends to lower: an if with merged results, a bounded loop with an index and
# carried values, a loop that exits early by 'while', and a pure function called from both sim and gpu code.
module control

fn @lerp(%a: i32, %b: i32, %t: i32) -> (i32) effect pure {
  %d = sub %b, %a
  %m = mul %d, %t
  %r = add %a, %m
  return %r
}

# Sums 0..7 and counts the even ones (an if inside a counted loop), then halves until below 4 (an early exit).
fn @count(%self: ptr, %env: ptr) -> () effect sim {
  %zero = const i32 0
  %one = const i32 1
  %two = const u32 2
  %sum, %evens = loop %i bound 8 carry(%s: i32 = %zero, %e: i32 = %zero) -> (i32, i32) {
    %ii = convert i64, %i
    %n = wrap i32, %ii
    %s2 = add %s, %n
    %r = rem %i, %two
    %z = const u32 0
    %even = eq %r, %z
    %e2 = if %even -> (i32) {
      %e3 = add %e, %one
      yield %e3
    } else {
      yield %e
    }
    next %s2, %e2
  }
  %start = const i32 100
  %four = const i32 4
  %small = loop bound 16 carry(%v: i32 = %start) -> (i32) {
    %h = div %v, %four
    %more = ge %h, %four
    next %h while %more
  }
  %l = call @lerp(%sum, %evens, %one) -> (i32)
  %total = add %l, %small
  store %total, %self + 0
  return
}

# A compute entry with a bounded loop; reads its invocation id.
fn @fill(%id: vec3<u32> @global_id) -> () effect gpu stage compute local(64, 1, 1) {
  %x = extract %id, 0
  %acc0 = const u32 0
  %acc = loop %k bound 4 carry(%a: u32 = %acc0) -> (u32) {
    %a2 = add.wrap %a, %k
    next %a2
  }
  %t = const i32 3
  %l = call @lerp(%t, %t, %t) -> (i32)
  return
}

# What the front end proved, carried to its uses: a divisor a condition guards, a shift count, a vector's divisors.
fn @facts(%a: i32, %b: i32, %v: vec2<u32>) -> (i32, vec2<u32>) effect pure {
  %zero = const i32 0
  %some = ne %b, %zero
  %q = if %some -> (i32) {
    %d = prove %b, -2147483648, 2147483647, nonzero
    %n = prove %a, -2147483647, 2147483647
    %x = div %n, %d
    yield %x
  } else {
    yield %zero
  }
  %mask = const i32 31
  %low = and %b, %mask
  %count = prove %low, 0, 31
  %r = shr %q, %count
  %d2 = prove %v, 1, 4294967295
  %w = rem %v, %d2
  return %r, %w
}
