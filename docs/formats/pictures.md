# Pictures

- **.dds**: DXT1, DXT3 and DXT5, and plain colours.
- **.tga**: true colour, plain or run-length packed.
- **.msk** only says which pixels of a picture can be clicked. The colours are in the `.dds` of the same name.
- Tables often name a `.tga` where the client has the same picture as `.dds`.

**What we write** is always `.dds` without smaller copies: DXT1 if the whole picture is opaque, else DXT3. DXT3 has 16 steps from
clear to opaque.
