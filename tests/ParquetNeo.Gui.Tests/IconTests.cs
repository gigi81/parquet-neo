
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
}
