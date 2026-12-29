# Picture tables

Maps and grounds don't name pictures but a table, such as `ani\plain.ani`, and a name in it. There are two forms.

**.ani** is a text file (GBK):

    [Puzzle0]
    FrameAmount=1
    Frame0=data/map/puzzle/plain/plain000.dds

**.json** beside or instead of it is an object with a list of pictures for each name:

    { "Puzzle0": ["data/map/puzzle/plain/plain000.dds"] }

- More than one picture makes an animation.
- Names don't depend on upper and lower case.
- If a name comes twice, the last counts. Seen in the game in a `.json`; for an `.ani` we assume the same.
- The map names the `.ani`, whichever form is there.

**Who reads which.** 5517 and 7878 have `.ani`. 5017 has `.json`, and the rewritten client reads only that: a ground whose
table is only there as `.ani` is plain yellow. OpenDMap writes the form the client has.
