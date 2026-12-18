# Six edits to one scene

Work in order. Save each complete version in its own folder T1 through T6 as slice.puck. Copy the previous version to start each edit. Keep earlier folders unchanged. From the trial root run `.\check.cmd T1` for the first folder and similarly for each later folder. Fix and repeat until you see ok or have made five attempts on that folder. Then move on even if it failed. Keep the final files. Use only the supplied page and checker for language help.

1. **T1** Write a module called Mover with a stick input called stick. Start horizontal x and vertical y at zero in wide fixed point. Each tick add the matching normalized stick component times a wide fixed constant called step, initially 0.02 metres. Clamp each result to minus 0.8 through 0.8 metres. Draw one triangle on black. Push its current centre and opaque orange colour (red 1, green 0.5, blue 0). In the world Zone bind one Mover to a local stick seat. Run at 60 ticks per second with budgets of 64 KiB CPU and 1 MiB GPU.
2. **T2** Double step. Change nothing else.
3. **T3** Add wide fixed state called travel, initially 0.25 metres. Every tick add the signed horizontal movement before clamping to travel, even at the edge. Keep the original motion.
4. **T4** Narrow travel to 16 integer and 16 fractional bits. Keep the default. Accumulate in wide precision and saturate on storage. Write the migration from T3, preserving both coordinates and saturating the old travel value into its new range.
5. **T5** Rename x to east without losing its value. Keep its identity and update every use. Remove the migration that was specific to the previous edit.
6. **T6** Add a world called Player at the same rate and budgets. Move the seat there and export its stick as intent. Give Zone a sampled port called visitor receiving that export. Steer its existing Mover from the port. Keep the module unchanged.
