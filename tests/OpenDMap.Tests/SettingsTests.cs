using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Input;
using OpenDMap.App;

namespace OpenDMap.Tests;

public sealed class SettingsTests
{
    /// <summary>Someone wrote into the file. What can be read of it counts, and the rest is as in a new one.</summary>
    [Theory, InlineData("{\"Clients\":null}"), InlineData("{\"Clients\":[null]}"), InlineData("{\"Recent\":null,\"RecentTextures\":null}"),
        InlineData("{\"Recent\":[null],\"RecentTextures\":[null]}"), InlineData("{\"PaintShape\":77,\"Shape\":77,\"Mode\":-1}")]
    public Task A_damaged_file_starts_all_the_same(string text) => Headless.Run(async () =>
    {
        using var folder = new TestFolder();
        using var client = TinyClient.WithGrounds(TinyKind.Json);
        File.WriteAllText(folder.In("settings.json"), text.Replace("}", ",\"PaintSize\":9}"));
        using var b = new WindowFixture(client.Folder, folder.Path);
        await b.Open("mud");
        foreach (var key in (Key[])[Key.T, Key.B, Key.V])
            b.Key(key);
        await b.OpenMenu("File");
        b.Key(Key.Escape);
        Assert.Equal(9, b.Get<NumericUpDown>("PaintSize").Value);
        await b.Close();
        Assert.DoesNotContain("77", File.ReadAllText(folder.In("settings.json")));
    });

    [Fact]
    public Task The_size_of_the_pictures_is_remembered() => Headless.Run(async () =>
    {
        using var folder = new TestFolder();
        Assert.Equal(TileGrid.UsualSide, new Settings().TileSize);
        using (var b = new WindowFixture(null, folder.Path))
        {
            b.Get<LibraryPanel>("Things").Tools.Size.Value = 100;
            Assert.Equal(100, b.Get<TexturePanel>("Textures").Tools.Size.Value); // one size for both
            b.Get<TexturePanel>("Textures").Tools.Size.Value = 120;
            await b.Close();
        }
        // someone wrote into the file
        foreach (var (written, shown) in ((double, double)[])[(120, 120), (5, TileGrid.LeastSide), (5000, TileGrid.MostSide)])
        {
            string file = folder.In("settings.json");
            Assert.True(written != 120 || File.ReadAllText(file).Contains("\"TileSize\":120"));
            File.WriteAllText(file, JsonSerializer.Serialize(new Settings { TileSize = written }));
            using var b = new WindowFixture(null, folder.Path);
            Assert.Equal(shown, b.Get<TexturePanel>("Textures").Tools.Size.Value);
            Assert.Equal(shown, b.Get<LibraryPanel>("Things").Tools.Size.Value);
        }
    });
}
