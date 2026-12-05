
namespace ParquetNeo.Gui.Tests;

/// <summary>The icon of the application.</summary>
public class IconTests
{
    [Test]
    public async Task TheWindow_HasTheIconOfTheApplication()
    {
        var size = await HeadlessApp.Session.Dispatch(
            () =>
            {
                var window = new MainWindow();
                var icon = window.Icon;
                var stream = Avalonia.Platform.AssetLoader.Open(new Uri("avares://ParquetNeo.Gui/Assets/app.png"));
                using var bitmap = new Avalonia.Media.Imaging.Bitmap(stream);
                window.Close();
                return (icon is not null, bitmap.PixelSize.Width, bitmap.PixelSize.Height);
            },
            CancellationToken.None);

        await Assert.That(size.Item1).IsTrue();
        await Assert.That(size.Item2).IsEqualTo(256);
        await Assert.That(size.Item3).IsEqualTo(256);
    }

    [Test]
    public async Task TheDockIcon_IsThere_AndSettingItWhereItIsNotMacOs_DoesNothing()
    {
        var (width, applied) = await HeadlessApp.Session.Dispatch(
            () =>
            {
                using var stream = Avalonia.Platform.AssetLoader.Open(new Uri("avares://ParquetNeo.Gui/Assets/app-dock.png"));
                using var bitmap = new Avalonia.Media.Imaging.Bitmap(stream);
                ParquetNeo.Gui.Platform.MacDockIcon.Apply();
                using var loaded = new Avalonia.Media.Imaging.Bitmap(new MemoryStream(ParquetNeo.Gui.Platform.MacDockIcon.Load()));
                return (bitmap.PixelSize.Width, loaded.PixelSize.Width == bitmap.PixelSize.Width);
            },
            CancellationToken.None);

        await Assert.That(width).IsEqualTo(512);
        await Assert.That(applied).IsTrue();
    }
}
