# Contributing

**No game files.** No file from a client and no picture made from one goes into this repository, not even into a test. The tests make
their own small clients (`TinyClient.cs`).

**Only your own code.** Nothing from leaked sources, and nothing from other editors unless its license fits the GPL v3. The pages
in [docs/formats](docs/formats/README.md) are the place for what you find out about a file: say how you know it.

**Where things are**

| Folder | What |
|---|---|
| `src/OpenDMap.Formats` | Reads and writes the game's files |
| `src/OpenDMap.Client` | A client folder with its packages and lists |
| `src/OpenDMap.Editing` | Maps, tools, projects, checks and installing, without a window |
| `src/OpenDMap.Rendering` | Draws maps, reads pictures |
| `src/OpenDMap.App` | The window |

**Before you send a change**

    dotnet test --project tests/OpenDMap.Tests
    sh scripts/real-clients.sh [-j <number>] <client folder> [<client folder> ...]

The second one only reads the clients, two at a time or as many as `-j` says. The first one skips the tests that need a client.

In `tests/OpenDMap.Tests/Helpers` are the parts that many tests share: `TinyClient` makes a small client, a `...Fixture` opens a map of
it (`WindowFixture` in the real window, `PaintFixture` and `ToolFixture` without one), and `...Helpers` have what one kind of test needs.
`TimingTests` only measures and writes down the times.

The build has to be free of warnings. Comments say why, not what. In the window we use names and no sentences; a tip is the name
and the key.
