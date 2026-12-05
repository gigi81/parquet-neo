using System.Runtime.InteropServices;
using Avalonia.Platform;

namespace ParquetNeo.Gui.Platform;

/// <summary>
/// The icon that macOS shows in the Dock and in the application switcher. A window's icon is not it: macOS takes that one from the bundle of
/// the application (its <c>.icns</c>), and an application that is run from the build folder, or with <c>dotnet</c>, has none, so the Dock shows
/// the icon of the executable. Asking the application for its icon is what makes it show up all the same.
/// </summary>
internal static class MacDockIcon
{
    private const string ObjC = "/usr/lib/libobjc.A.dylib";

    /// <summary>Sets the icon of the application; nothing is done where it is not macOS, and a failure is not a reason to stop the application.</summary>
    public static void Apply()
    {
        if (!OperatingSystem.IsMacOS())
        {
            return;
        }

        try
        {
            SetIcon(Load());
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException or IOException or InvalidOperationException)
        {
            // The icon is a nicety: the application works with the one of the executable.
        }
    }

    /// <summary>The PNG of the icon, from the resources of the application.</summary>
    internal static byte[] Load()
    {
        using var stream = AssetLoader.Open(new Uri($"avares://{typeof(MacDockIcon).Assembly.GetName().Name}/Assets/app-dock.png"));
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    private static void SetIcon(byte[] png)
    {
        nint application = Send(objc_getClass("NSApplication"), sel_registerName("sharedApplication"));
        nint data = SendBytes(objc_getClass("NSData"), sel_registerName("dataWithBytes:length:"), png, (nuint)png.Length);
        nint image = Send(Send(objc_getClass("NSImage"), sel_registerName("alloc")), sel_registerName("initWithData:"), data);
        if (application != 0 && image != 0)
        {
            Send(application, sel_registerName("setApplicationIconImage:"), image);
        }
    }

    [DllImport(ObjC, EntryPoint = "objc_getClass", CharSet = CharSet.Ansi)]
    private static extern nint objc_getClass(string name);

    [DllImport(ObjC, EntryPoint = "sel_registerName", CharSet = CharSet.Ansi)]
    private static extern nint sel_registerName(string name);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern nint Send(nint receiver, nint selector);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern nint Send(nint receiver, nint selector, nint argument);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern nint SendBytes(nint receiver, nint selector, byte[] bytes, nuint length);
}
