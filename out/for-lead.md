The checker accepts `cells[x]` using the initial `x = 0`, but `move()` runs first and the emitted shader reads `cells[2]` outside `0..=1`. Expect `R005`.

```puck
module Test
fn after(read: fn() -> i32, move: fn()) -> i32 { move() return read() }
pass cells: compute(2) { kernel(i: element_index) -> i32 { i } }
pass seen: compute(2) {
  kernel(i: element_index) -> i32 {
    var x: i32 = 0
    let n = after(read = () { cells[x] }, move = () { x = 2 })
    return n
  }
}
```
