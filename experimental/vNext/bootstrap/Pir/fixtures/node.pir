# What only CPU code has (spec/pir.md §3.2), and only the node mostly: a read-only table, a data cell, externals of
# both kinds, a frame buffer, strided addresses, words threads share, calls through an address, and a function the OS enters.
module node

table @primes u32 [2, 3, 5, 7]

table @name u8 [112, 117, 99, 107, 0]

cell @context

extern @Answer.answer puck "Answer" "answer" () -> (u32) effect pure

extern @GetStdHandle win64 "kernel32.dll" "GetStdHandle" (u32) -> (ptr) effect node

extern @printf sysv "libc.so.6" "printf" version "GLIBC_2.2.5" (ptr, ...) -> (i32) effect node

fn @prime(%i: u32) -> (u32) effect pure {
  %three = const u32 3
  %m = min %i, %three
  %at = prove %m, 0, 3
  %p = lookup u32, @primes, %at
  %a = call @Answer.answer() -> (u32)
  %r = add.wrap %p, %a
  return %r
}

fn @run(%host: ptr, %arena: ptr) -> (u32) effect node {
  %s = address @name
  %n = const u64 4
  %log = load ptr, %host + 56
  callptr puck %log(%s, %n)
  %buffer = stack 64
  %two = const u32 2
  %at = index %buffer, %two, 8
  store %n, %at + 0
  %one = const u32 1
  %h = call @GetStdHandle(%one) -> (ptr)
  %cell = address @context
  store %h, %cell + 0
  %bits = convert u64, %h
  store %bits, %cell + 8
  %was = atomic.exchange u64, %cell + 16, %bits
  %before = atomic.add u32, %cell + 24, %one
  %held = atomic.swap_if u64, %cell + 16, %was, %n
  %c = call @printf(%s, %n) -> (i32)
  %callback = address @window
  %t = load ptr, %host + 72
  %x = callptr win64 %t(%callback, %one) -> (u32)
  return %x
}

fn @window(%handle: ptr, %message: u32) -> (i64) effect node inbound win64 {
  %r = const i64 0
  return %r
}
