# A thread beside one that waits

Two threads of one core share its units, so the way in which one waits costs the other. [beside.py](beside.py) has a loop
work on one thread while the other one waits in one of four ways, all in [beside.s](beside.s). Its head says how to build
it. This is why the team waits with `pause()` ([spec/lang.md](../../../spec/lang.md)).

Counts of the clock for a turn of the loop on a Steam Deck (Zen 2), the middle of seven, and what it loses:

| The other thread | Additions and a product | Vectors | Divisions |
|---|---|---|---|
| is not there | 2.52 | 1.55 | 16.1 |
| asks again and again | 3.22, 28 % | 2.41, 56 % | 16.1, nothing |
| divides 32 bits, eight times between two questions | 40.2, 16 times as long | 20.3, 13 times | 37.3, 2.3 times |
| divides 64 bits, eight times | 6.33, 2.5 times | 47.3, 31 times | 62.8, 3.9 times |
| `pause` | 2.44, nothing | 1.66, 8 % | 16.1, nothing |

One `pause` takes 65 counts here.
