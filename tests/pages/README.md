# Views at the end of a page

`pages` goes over views whose memory ends where they do. It has one page between two
that are reserved and not committed. A view of `u8`, `u16`, `u32` or `u64` lies at the end of that
page, and then at its start, with every length from 0 to 200. The [program](pagetrials.puck)
searches, counts, compares, copies and moves there, by loops of its own and by `Views`, `Lists`
and `BitWords`.

A loop that does several turns at once reads whole blocks. One that reads past the end and takes
no notice of what it found gives the right answer, so [`rows`](../../tools/fuzz/README.md) cannot see it. Here
the system stops the program.

    bootstrap/seed/puckc link tests/pages src/host/faults.puck src/host/gates.puck src/host/linux --platform linux --out-file out/pages/pages
    out/pages/pages

It says `begun` and four numbers, and ends with 0. The numbers are the same, for each width gets the same
questions. With any argument it reads one byte too many, and has to be stopped.

For Windows take `src/host/win`, `--platform windows` and `out/pages/pages.exe`. To check it, give
`check` the same paths, and `src/system/*.puck` with `src/system/linux` or `src/system/win` besides, which `link` finds by
itself.

A compiler whose last block of a loop ends one element too far is stopped here, and so is one whose
block of turns that go down lies one element too low.
