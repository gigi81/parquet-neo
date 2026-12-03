# ParquetNeo.Gui: a desktop viewer

`ParquetNeo.Gui` is a Parquet viewer for Windows, macOS and Linux, built with [Avalonia](https://avaloniaui.net/) on `ParquetNeo` and the Snappy, LZ4 and Zstandard codec packages. It is
made to open files that are too big to look at any other way: it opens at once, shows what the file says about each column at the top, and
reads rows only when you scroll to them.

![The window](gui-window.png)

It is an application and not a package: it is in `src/ParquetNeo.Gui` and is not published to NuGet.

## Running it

```bash
dotnet run --project src/ParquetNeo.Gui -c Release                       # then Open… or drop a file on the window
dotnet run --project src/ParquetNeo.Gui -c Release -- path/to/file.parquet
```

### A Windows build to download

Every run of CI (on a pull request, and on `main`) builds the viewer for Windows and keeps it as a download, so that it can be tried without building anything:

1. On GitHub, open the run (Actions, CI), and download from *Artifacts* the `ParquetNeo.Gui-<version>-win-x64.zip` (`win-arm64` for a processor that is ARM).
2. Unzip it anywhere and run `ParquetNeo.Gui.exe`.

There is no installer and nothing to install: .NET is in the zip (it is about 55 MB), and no administrator rights are needed. To remove it, delete the folder.
The build is not signed, so Windows SmartScreen may warn ("More info", "Run anyway"; or unblock the zip in its Properties before unzipping). A job on Windows
starts the build, opens a file written for the purpose, checks that its window shows the file and answers, and keeps a picture of the screen (`viewer-on-windows.png`)
in the same run.

To make a program to hand to someone, publish it for a platform (a portable publish carries the native libraries of every platform, and is large):

```bash
dotnet publish src/ParquetNeo.Gui -c Release -r linux-x64 --self-contained false -o publish    # win-x64, osx-arm64, ...
```

## What it shows

- **Statistics at the top.** Over the rows, every column has a header with its name, its type, the number of nulls (and their share), the
  smallest and the largest value, and the size it takes in the file with its compression and encodings. They come from the footer, so they
  are there as soon as the file opens, however big it is. Hover over a header for the whole text of what is cut, how many values are
  stored, how many row groups have statistics, and the size once decompressed.
- **The rows, as a grid.** Numbers are at the right of their cell, nulls are in italics, and the types are shown as what they mean: dates,
  times and timestamps (with their unit, and `Z` when they are in UTC), exact decimals, UUIDs, half floats, unsigned integers; binary values
  are shown as text when they read as text, and as hexadecimal when they do not.
- **Nested data.** Every leaf column of the schema is a column: the fields of a struct are `address.city`, the elements of a list are
  `tags[]` with the values of a row between brackets, and the keys and values of a map are `prices{}.key` and `prices{}.value`.

| Keys and mouse | |
|---|---|
| Arrow keys, Page Up/Down, Home/End, Ctrl+Home/End | move the selected cell |
| Ctrl+C | copy the whole text of the selected cell |
| Ctrl+O | open a file |
| Mouse wheel, Shift + wheel | scroll the rows, the columns |
| Drag the border of a header | resize a column |
| Go to row… (toolbar) | scroll to a row |

## How it stays fast and small

- **Opening reads the footer and nothing else.** The columns, the row groups and their offsets are known at once.
- **Only what is on the screen is read, and only that is kept.** The grid draws the visible rows of the visible columns itself, and asks for the
  *column chunks* (one column of one row group) that they are in. A few threads read them in the background, each with a reader of its own,
  and a cell that is not read yet is a placeholder, so scrolling never waits. The chunks of the next row group, in the direction you scroll
  in, are read after the ones on the screen.
- **Values are kept as they are stored.** A chunk is an array of its type: a million integers are 8 MB, a million strings are two arrays (the
  bytes, and where each starts), not a million objects. A value becomes text only when its cell is drawn.
- **Memory is capped.** The chunks in memory are kept under a budget (256 MB at first; the toolbar changes it): when it is passed, the ones used
  least recently go, and the ones on the screen never do. The status bar says how much is in memory.

On a file of 2 million rows and 222 MB, opening takes no time, reading the last rows of a column of numbers takes about 15 ms, and a column of
text about 60 ms, and what is kept in memory is a few megabytes. (`LargeFileTests` in `tests/ParquetNeo.Gui.Tests` prints these.)

## Limits

- It reads files from the disk; there is no reading from S3 or Azure yet, although the libraries it is built on have it.
- It does not sort, filter or edit: the rows are shown in the order of the file. To find a row, go to it by number.
- A list that is inside another list is shown flattened, as one list of all its values.
- A row group that has more than about a billion values in one column is not shown (the cell says why).
- The Native AOT and trimmed publish of the application have not been tried.

## Tests

`tests/ParquetNeo.Gui.Tests` tests the part that has no screen (how values are shown, how chunks are read, the statistics, the cache, the
files of millions of rows) with files written by ParquetNeo, and the window itself with Avalonia's headless platform: it draws the window for
real, and the tests use the keyboard and the mouse on it. Set `PARQUETNEO_GUI_SCREENSHOTS` to a folder to have the tests save pictures of the
window there.
