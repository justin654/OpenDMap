namespace OpenDMap.App;

/// <summary>The texts that the project file puts into the program: the guide, the license and the notices.</summary>
internal static class EmbeddedText
{
    public static string Read(string name)
    {
        using var file = new StreamReader(typeof(EmbeddedText).Assembly.GetManifestResourceStream(name)!);
        return file.ReadToEnd().ReplaceLineEndings("\n");
    }
}
