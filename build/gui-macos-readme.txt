ParquetNeo viewer for macOS
===========================

A viewer for Parquet files. It opens a file at once, shows what the file says about
each column at the top (nulls, smallest and largest value, size), and reads the rows
as you scroll to them, filters them by conditions on any column, and sorts them.

Installing
----------
There is nothing to install and no administrator rights are needed:

  1. Open the zip (double click it), and drag ParquetNeo to the Applications folder
     (or anywhere else).
  2. Open it.

.NET is included, so it does not have to be installed. To remove it, move it to the Bin.
There is one build for Macs with Apple silicon (osx-arm64) and one for Macs with an
Intel processor (osx-x64): the name of the zip says which.

macOS may refuse to open it
---------------------------
This build is not signed with a developer certificate and is not notarized, so macOS
may say that "ParquetNeo is damaged" or that it cannot check it for malware, when the
zip was downloaded from the internet. Allow it once, in one of two ways:

  - Right click (or Control-click) ParquetNeo, choose Open, and choose Open again; or
  - in a Terminal, take the mark of the download off it:
        xattr -dr com.apple.quarantine /Applications/ParquetNeo.app

Using it
--------
  - Open a file with the Open button (Cmd+O), or drop a file on the window.
  - From a Terminal, to open a file: /Applications/ParquetNeo.app/Contents/MacOS/ParquetNeo.Gui path/to/file.parquet
    (opening a file by dropping it on the icon of the Dock, or with Open With, is not supported yet).
  - Click a column header to sort; Cmd+F opens the filters.

More: https://gigi81.github.io/parquet-neo/articles/gui.html
