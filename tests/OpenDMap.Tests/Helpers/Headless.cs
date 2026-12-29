using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;

namespace OpenDMap.Tests;

/// <summary>
/// The one session without a screen in which all tests of the window and the dialogs run, one after the other. It really draws.
/// </summary>
public static class Headless
{
    private static readonly Lazy<HeadlessUnitTestSession> Session = new(() => HeadlessUnitTestSession.StartNew(typeof(Headless)));

    /// <summary>
    /// The whole window is drawn before and after every event of the mouse and the keyboard, and up to ten times each while
    /// something moves by itself. So the buttons don't shrink and grow here, and the picture has Skia's own order of colours.
    /// </summary>
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App.App>().UseSkia().WithInterFont()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false, FrameBufferFormat = PixelFormat.Bgra8888 })
        .AfterSetup(app =>
            app.Instance!.Styles.Add(new Style(x => x.Is<Button>()) { Setters = { new Setter(Animatable.TransitionsProperty, null) } }));

    /// <summary>Runs a test on the session's own thread.</summary>
    public static Task Run(Func<Task> test) => Session.Value.Dispatch(async () =>
    {
        await test();
        return true;
    }, Stop);

    /// <summary>Saves what a window looks like now into the folder OPENDMAP_PICTURES, if that is set.</summary>
    public static void Shoot(TopLevel window, string name)
    {
        using var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        if (Environment.GetEnvironmentVariable("OPENDMAP_PICTURES") is not { Length: > 0 } folder)
            return;
        Directory.CreateDirectory(folder);
        frame.Save(Path.Combine(folder, name + ".png"), new PngBitmapEncoderOptions());
    }
}
