# What a mark covers

A mark connects linked bytes to frozen PIR under the assumptions in
[Marks.cs](Marks.cs). An error shared by the checker and lowering can
survive every comparison. Keep [CPU checks](cpu/Program.cs) independent
of the instruction model and exercise both target selections.

The induction for views joins separate checks by hand. Read the length,
address and overlap assumptions in [the view marks](marks-views.txt)
before applying a result to a caller. A changed binding invalidates
the result even when the function still has the same name.
