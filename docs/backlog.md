# Backlog

Wanted, but not started. Where the desktop is heading as a whole is in [The desktop](desktop.md#where-it-is-going).

- **The panel on any monitor, or on all of them.** It is on the main one, which is always at the left.
- **Other arrangements of monitors**, such as one above another.
- **A laptop's own screen off while its lid is closed** and another monitor is in use.
- **Dragging files out of the file manager** into other programs. Copying and pasting works.
- **Desktop icons placed by hand.** They arrange themselves down the left.
- **"Show in folder"** from browsers, which ask for it over D-Bus (`org.freedesktop.FileManager1`).
- **Drawing only what has changed.** Every screen is drawn whole whenever anything on any of them changes; see
  [Benchmarks](benchmarks.md#what-the-numbers-say).
- **A steadier pace without a monitor.** In a window and in memory, the next frame waits 16 ms from the end of the
  last one rather than from its start, so drawing takes away from the frame rate.
