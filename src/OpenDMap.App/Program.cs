using Avalonia;

namespace OpenDMap.App;

internal static class Program
{
    /// <summary>OpenDMap [client folder [map]], OpenDMap --picture ..., or OpenDMap --mcp ... (see McpCommand).</summary>
    [STAThread]
    public static int Main(string[] args)
    {
        if (args is ["--mcp", ..])
            return McpCommand.Run(args[1..]);
        if (args is not ["--picture", ..])
            return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        PictureCommand.UseConsoleOfCaller();
        return PictureCommand.Run(args[1..]);
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont()
        // room for all pictures of a view: the default of 29 MB is too little for a large part of a map, and all would be sent again
        // for each drawing
        .With(new SkiaOptions { MaxGpuResourceSizeBytes = 256L << 20 });
}
