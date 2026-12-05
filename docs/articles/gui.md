# ParquetNeo.Gui: a desktop viewer

![The icon of the application](gui-icon.png)

`ParquetNeo.Gui` is a Parquet viewer for Windows, macOS and Linux, built with [Avalonia](https://avaloniaui.net/) on `ParquetNeo` and the Snappy, LZ4 and Zstandard codec packages. It is
made to open files that are too big to look at any other way: it opens at once, shows what the file says about each column at the top, and
reads rows only when you scroll to them.

![The window](gui-window.png)

It is an application and not a package: it is in `src/ParquetNeo.Gui` and is not published to NuGet. Its icon (staggered tiles, like the columns and row groups of a file, or a parquet floor) is drawn in `src/ParquetNeo.Gui/Assets/app.svg`; `app.ico` is the one of the Windows executable (the explorer, the task bar) and `app.png` the one of the window. On macOS the Dock and the application switcher show `app-dock.png` (the same, with the margin that macOS icons have), which the application sets itself when it starts, so that it shows even when it is run from the build folder or with `dotnet`. A bundle (`ParquetNeo.app`) takes `app.icns` as the `CFBundleIconFile` of its `Info.plist`.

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

### Linux and macOS builds to download

The same run of CI builds the viewer for Linux and for macOS, each for Intel/AMD and for ARM processors, and keeps them as downloads (*Artifacts* of the run). Like the Windows build they are
self-contained (.NET is in them) and are about 40 to 55 MB; a job on Linux and one on macOS start the build, open a file written for the purpose, and keep a picture of the screen.

| System | Download | Install |
|---|---|---|
| Debian, Ubuntu, Mint… | `parquetneo_<version>_amd64.deb` (`arm64`) | `sudo apt install ./parquetneo_<version>_amd64.deb`; remove with `sudo apt remove parquetneo` |
| Any Linux | `ParquetNeo.Gui-<version>-linux-x64.tar.gz` (`linux-arm64`) | unpack it and run `./install.sh` (for you only, in `~/.local`, no administrator rights; `./install.sh --remove` removes it) |
| macOS | `ParquetNeo.Gui-<version>-osx-arm64.zip` (Apple silicon) or `osx-x64` (Intel) | open the zip and drag `ParquetNeo.app` to Applications |

- **Linux.** Both ways put **ParquetNeo** in the menu of applications with its icon, and make it the program that opens `.parquet` files (`parquetneo path/to/file.parquet` from a terminal).
  The task bar and the switcher find the icon of a window from that menu entry (`StartupWMClass=ParquetNeo.Gui`), so install it rather than only unpack it. It needs a desktop with X11
  or Wayland (through XWayland) and the libraries that desktops have (fontconfig, libX11, ICU).
- **macOS.** `ParquetNeo.app` is a bundle with its icon (`app.icns`, so the Dock and the application switcher show it) and is signed *ad hoc* (without a certificate), which the Macs with Apple
  silicon ask for. It is **not signed with a developer certificate and not notarized**, so a copy that is downloaded from the internet is refused the first time: right click it, choose *Open*,
  and *Open* again (or `xattr -dr com.apple.quarantine ParquetNeo.app`). Opening a file by dropping it on the Dock icon, or with *Open With*, is not supported yet: use *Open…* in the window,
  drop the file on the window, or give the path on the command line.
- The scripts that make these are in `build/` (`gui-linux.sh <rid> <folder>`, `gui-macos.sh <rid> <folder>`), so a package can be made on one's own machine (`gui-linux.sh` needs `dpkg-deb`).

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

## Filtering the rows

![The window with three filters: two of them applied, one with a value that is not a number](gui-filters.png)

**Filters** (toolbar, or Ctrl+F) opens a panel at the side of the grid. A condition is a column, what is asked of it, and a value; the panel
has as many as you like, and a row has to hold **all** of them or **any** one (the choice is at the top). The value is read as the column
stores values: `2024-01-31` or `2024-01-31 13:45:00` for dates and timestamps, `13:45:00` for times, `206.25` for exact decimals (compared
exactly, not as floating point numbers), a UUID for UUIDs, `0xDEADBEEF` for bytes. A value that is not valid says so under the condition, and
that condition is left out until it is.

| Column | What can be asked |
|---|---|
| numbers, dates, times, timestamps, decimals | `=` `≠` `<` `≤` `>` `≥` |
| text | the same, and *contains*, *does not contain*, *starts with*, *ends with* (the case of letters does not count unless *Match case* is checked) |
| bytes | `=` `≠` and the ones of text, on the bytes |
| UUID, boolean | `=` `≠` |
| any | *is null*, *is not null* |

- A right click on a header offers to filter by its column; on a cell, to show the rows that have the same value as it, or another one, or one
  at least as large or at most as large as it (or, on a null, the rows that are null or are not).
- *≠* and *does not contain* are the opposite of *=* and *contains*, so a null holds them. For a column that is a list (`tags[]`), a row holds a
  condition when any value of its list does, and *is null* is about the list.
- The rows are shown as the scan finds them, so the first ones are there at once. The numbers at the left of the rows stay the numbers of the
  rows **in the file**, and *Go to row* takes such a number (the next row that is shown, if that one is not). The status bar says
  *857 of 5,000 rows*, and the panel how far the scan is.
- **Row groups are skipped by their statistics.** A row group whose minimum and maximum for the column say that no row of it can hold the
  condition is not read at all (the panel counts them): a filter on the last rows of a file of 2 million rows takes about 20 ms. The others
  are read a column chunk at a time, up to four at once, and thrown away as soon as they are scanned (the cache is not filled with them);
  what is kept is the position of each row that holds the filter, nothing for a row group of which every row does. A text filter on every
  row of that file takes about 250 ms.

## Sorting the rows

![The window with its rows in order by a text column, descending: the header has a mark](gui-sorting.png)

**Click a header** to put the rows in order by that column: the first click is ascending (▲), the second descending (▼), the third puts the
rows back in the order of the file, and a click on another column starts again at ascending. The right click on a header or a cell offers the
same (*Sort … ascending*, *Sort … descending*, *Clear the sort*). The status bar says *sorted by Name ▼*, or how far the reading of the column is.

- The rows that have no value (null, or NaN) are **last**, whichever way the order goes, and rows with the same value stay in the order of the file.
- Numbers, dates, times, timestamps, booleans, exact decimals and unsigned integers are ordered as what they are; text, bytes and UUIDs are ordered
  by their bytes, so with text capital letters come before small ones (*Zebra* before *apple*) and accents after the letters. A column that is a
  list (`tags[]`) cannot be ordered by.
- It works with the filters: the rows that a filter lets through are the ones in order, and when the filter changes the order is made again (it
  waits for the scan of the filter to finish).
- The numbers at the left of the rows stay the numbers of the rows **in the file**, so you can see where a row was.
- **What it costs.** The whole column is read once (up to four row groups at a time, without filling the cache) and what is kept is the order,
  4 bytes per row, plus the column while it is put in order. A file of a million rows is ordered by a number in about 260 ms and by text in about
  450 ms. After that, the grid reads the cells of the rows that are on the screen, which are in as many row groups as the order scatters them
  into, so the first screen after ordering a very large file by a column with no order in the file can take a moment.

| Keys and mouse | |
|---|---|
| Arrow keys, Page Up/Down, Home/End, Ctrl+Home/End | move the selected cell |
| Ctrl+C | copy the whole text of the selected cell |
| Ctrl+O | open a file |
| Ctrl+F | open or close the filters |
| Right click | filter by the column, or by the value of the cell; sort by the column |
| Click on a header | order the rows by the column: ascending, descending, as in the file |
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
- It does not edit. Sorting is by one column at a time, the text is ordered by its bytes (not by language), and the order is kept in memory, 4 bytes
  per row, and the column that is ordered by is read whole to make it: a file of a billion rows takes gigabytes and a long time.
- A filter keeps the position of each row that holds it, 4 bytes each: a filter that lets through most of a file of a billion rows takes gigabytes.
- Filters are about one column at a time: there is no *between* (use two conditions), no list of values, and no condition that compares two columns.
- A list that is inside another list is shown flattened, as one list of all its values.
- A row group that has more than about a billion values in one column is not shown (the cell says why).
- The Native AOT and trimmed publish of the application have not been tried.

## Tests

`tests/ParquetNeo.Gui.Tests` tests the part that has no screen (how values are shown, how chunks are read, the statistics, the cache, the
files of millions of rows) with files written by ParquetNeo, and the window itself with Avalonia's headless platform: it draws the window for
real, and the tests use the keyboard and the mouse on it. Set `PARQUETNEO_GUI_SCREENSHOTS` to a folder to have the tests save pictures of the
window there.
