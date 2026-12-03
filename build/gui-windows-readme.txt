ParquetNeo viewer for Windows
=============================

A viewer for Parquet files. It opens a file at once, shows what the file says about
each column at the top (nulls, smallest and largest value, size), and reads the rows
as you scroll to them.

Installing
----------
There is nothing to install and no administrator rights are needed:

  1. Unzip this folder anywhere (your Downloads or Desktop folder is fine).
  2. Run ParquetNeo.Gui.exe.

.NET is included, so it does not have to be installed. To remove it, delete the folder.

Using it
--------
  - Open a file with the Open button (Ctrl+O), or drop a file on the window.
  - ParquetNeo.Gui.exe path\to\file.parquet opens a file from the command line.
  - Arrow keys, Page Up/Down and Ctrl+Home/End move; Ctrl+C copies the selected cell.
  - Drag the border between two column headers to resize a column.

Windows may warn
----------------
This build is not signed, so Windows SmartScreen can say that it protected your PC.
Choose "More info", then "Run anyway". If the zip was downloaded from the internet,
you can also right-click it, open Properties, and tick "Unblock" before unzipping.

More: https://gigi81.github.io/parquet-neo/articles/gui.html
