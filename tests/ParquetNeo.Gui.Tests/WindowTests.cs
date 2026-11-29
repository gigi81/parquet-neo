using Avalonia;
using Avalonia.Headless;
using Avalonia.Threading;
using ParquetNeo.Gui.Controls;
using ParquetNeo.Gui.Data;

namespace ParquetNeo.Gui.Tests;

/// <summary>The window, drawn with no screen: that it shows the file, and a picture of it to look at.</summary>
public class WindowTests
{
    /// <summary>Where to save the pictures, when asked: <c>PARQUETNEO_GUI_SCREENSHOTS</c> names a folder.</summary>
    private static string? ScreenshotFolder => Environment.GetEnvironmentVariable("PARQUETNEO_GUI_SCREENSHOTS");

    [Test]
    public async Task TheWindow_ShowsTheColumnsTheirStatisticsAndTheFirstRows()
    {
        using var folder = new TempFolder();
        string path = folder.Write("sample.parquet", Enumerable.Range(0, 5000).Select(TempFolder.Make), 1000);

        var result = await HeadlessApp.Session.Dispatch(
            async () =>
            {
                var window = new MainWindow { Width = 1280, Height = 720 };
                window.Show();
                await window.OpenAsync(path);
                var grid = window.GridView.Canvas;

                // The values are read as the grid is drawn: draw, wait for them, draw again.
                for (int frame = 0; frame < 100; frame++)
                {
                    Dispatcher.UIThread.RunJobs();
                    AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                    await Task.Delay(20);
                    if (window.Document!.Cell(0, 0).State == CellState.Value && window.Document.StatsOf(0) is not null)
                    {
                        break;
                    }
                }

                Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                var frameBitmap = window.CaptureRenderedFrame()!;
                string? saved = null;
                if (ScreenshotFolder is { } screenshots)
                {
                    Directory.CreateDirectory(screenshots);
                    saved = Path.Combine(screenshots, "window.png");
                    frameBitmap.Save(saved, new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
                }

                var summary = (window.Document!.Cell(0, 0).Text, window.Document.Cell(10, 1).Text, grid.ExtentHeight, frameBitmap.PixelSize);
                window.Close();
                return summary;
            },
            CancellationToken.None);

        await Assert.That(result.Item1).IsEqualTo("0");
        await Assert.That(result.Item2).IsEqualTo("name-10");
        await Assert.That(result.Item3).IsEqualTo(5000 * ParquetGrid.RowHeight);
        await Assert.That(result.Item4.Width).IsGreaterThan(1000);
    }

    [Test]
    public async Task TheDarkTheme_ScrolledToARowWithASelectionAndTheColumnsOfAGroup_IsDrawn()
    {
        using var folder = new TempFolder();
        string path = folder.Write("sample.parquet", Enumerable.Range(0, 5000).Select(TempFolder.Make), 1000);

        var result = await HeadlessApp.Session.Dispatch(
            async () =>
            {
                Application.Current!.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
                var window = new MainWindow { Width = 1280, Height = 720 };
                window.Show();
                await window.OpenAsync(path);
                var grid = window.GridView.Canvas;

                // Row 2,500 is in the third row group, and the last columns (a list, and the columns of a group) are to the right.
                grid.GoToRow(2499);
                grid.ScrollTo(grid.ExtentWidth, grid.VerticalOffset);
                for (int frame = 0; frame < 100; frame++)
                {
                    Dispatcher.UIThread.RunJobs();
                    AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                    await Task.Delay(20);
                    if (window.Document!.Cell(2499, window.Document.Columns.Count - 1).State != CellState.Loading)
                    {
                        break;
                    }
                }

                Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                var frameBitmap = window.CaptureRenderedFrame()!;
                if (ScreenshotFolder is { } screenshots)
                {
                    Directory.CreateDirectory(screenshots);
                    frameBitmap.Save(Path.Combine(screenshots, "window-dark.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
                }

                var summary = (grid.SelectedRow, grid.VerticalOffset, grid.HorizontalOffset, window.Document!.Cell(2499, window.Document.Columns.Count - 1).Text);
                window.Close();
                Application.Current.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Default;
                return summary;
            },
            CancellationToken.None);

        await Assert.That(result.Item1).IsEqualTo(2499);
        await Assert.That(result.Item2).IsEqualTo(2499 * ParquetGrid.RowHeight);
        await Assert.That(result.Item3).IsGreaterThan(0);
        await Assert.That(result.Item4).IsEqualTo("12499");
    }
}
