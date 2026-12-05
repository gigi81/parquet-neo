ParquetNeo viewer for Linux
===========================

A viewer for Parquet files. It opens a file at once, shows what the file says about
each column at the top (nulls, smallest and largest value, size), and reads the rows
as you scroll to them, filters them by conditions on any column, and sorts them.

Installing
----------
There are two ways, and neither needs more than what is here (.NET is included):

  - The .deb (Debian, Ubuntu, Mint, ...):   sudo apt install ./parquetneo_<version>_<arch>.deb
    (removing it: sudo apt remove parquetneo)

  - This .tar.gz (any distribution):        ./install.sh
    It installs for you only, in ~/.local, with no administrator rights.
    (removing it: ./install.sh --remove)

Both add ParquetNeo to the menu of applications, with its icon, and make it the
program that opens .parquet files. It can also be run without installing it: unpack
the folder app/ anywhere and run app/ParquetNeo.Gui.

Using it
--------
  - Open a file with the Open button (Ctrl+O), or drop a file on the window.
  - parquetneo path/to/file.parquet opens a file from the command line.
  - Click a column header to sort; Ctrl+F opens the filters.

What it needs
-------------
A desktop with X11 or Wayland (through XWayland), and the libraries that a desktop has:
fontconfig, libX11, libICE, libSM and ICU (libicu). If it does not start and says
that it could not find ICU, install libicu (apt install libicu74, or the one that
your distribution has).

The icon of the task bar
------------------------
Desktops find the icon of a window from the entry of the menu (parquetneo.desktop),
which both ways of installing add. A copy that is only unpacked and run has the
generic icon in the task bar of some desktops (GNOME); installing it fixes that.

More: https://gigi81.github.io/parquet-neo/articles/gui.html
