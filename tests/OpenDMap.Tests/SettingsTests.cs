using System.Text.Json;
using OpenDMap.App;

namespace OpenDMap.Tests;

public sealed class SettingsTests
{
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
