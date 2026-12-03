using Avalonia;
using Avalonia.Headless;

namespace ParquetNeo.Gui.Tests;

/// <summary>Starts the application with no screen, drawing for real (Skia), so that a window can be drawn and its picture looked at.</summary>
public static class HeadlessApp
{
    private static readonly Lazy<HeadlessUnitTestSession> Started = new(() => HeadlessUnitTestSession.StartNew(typeof(HeadlessApp)));

    public static HeadlessUnitTestSession Session => Started.Value;

    /// <summary>The builder that the session looks for.</summary>
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<ParquetNeo.Gui.App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}
