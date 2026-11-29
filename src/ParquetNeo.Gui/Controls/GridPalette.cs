using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Styling;

namespace ParquetNeo.Gui.Controls;

/// <summary>The colours of the grid, for the light and for the dark theme.</summary>
internal sealed class GridPalette
{
    public static readonly GridPalette Light = new(
        background: "#FFFFFF",
        header: "#F3F5F8",
        line: "#D5DAE1",
        gridLine: "#EBEEF2",
        alternate: "#FAFBFC",
        text: "#1F2937",
        muted: "#6B7280",
        selectedRow: "#E6F0FF",
        accent: "#2563EB",
        error: "#DC2626",
        placeholder: "#E8EBF0");

    public static readonly GridPalette Dark = new(
        background: "#12161C",
        header: "#1B212B",
        line: "#323B49",
        gridLine: "#222A35",
        alternate: "#161B22",
        text: "#E5E9F0",
        muted: "#8B95A5",
        selectedRow: "#1D3556",
        accent: "#5B9DFF",
        error: "#F87171",
        placeholder: "#252D39");

    private GridPalette(string background, string header, string line, string gridLine, string alternate, string text, string muted, string selectedRow, string accent, string error, string placeholder)
    {
        Background = Brush(background);
        Header = Brush(header);
        Line = new ImmutablePen(Brush(line), 1);
        GridLine = new ImmutablePen(Brush(gridLine), 1);
        Alternate = Brush(alternate);
        Text = Brush(text);
        Muted = Brush(muted);
        SelectedRow = Brush(selectedRow);
        Accent = Brush(accent);
        AccentPen = new ImmutablePen(Brush(accent), 2);
        Error = Brush(error);
        Placeholder = Brush(placeholder);
    }

    public IBrush Background { get; }

    public IBrush Header { get; }

    public IPen Line { get; }

    public IPen GridLine { get; }

    public IBrush Alternate { get; }

    public IBrush Text { get; }

    public IBrush Muted { get; }

    public IBrush SelectedRow { get; }

    public IBrush Accent { get; }

    public IPen AccentPen { get; }

    public IBrush Error { get; }

    public IBrush Placeholder { get; }

    /// <summary>The palette for a theme variant.</summary>
    public static GridPalette For(ThemeVariant? variant) => variant == ThemeVariant.Dark ? Dark : Light;

    private static ImmutableSolidColorBrush Brush(string color) => new(Color.Parse(color));
}
