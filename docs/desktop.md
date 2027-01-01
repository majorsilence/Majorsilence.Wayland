# The desktop

Majorsilence Desktop is a Wayland desktop for Linux in one program: the compositor, panel, launcher, notifications,
lock screen, settings and file manager. It is written in C# and compiled ahead of time with Native AOT.

This page says what it is for, what it does and does not do, and where it is going. The [README](../README.md) tells
how to install and use it, and [Benchmarks](benchmarks.md) how much it needs.

## What it is for

- **A small desktop that is ready to use.** Windows, a panel, sound, networks, notifications and a lock screen work
  from the first login, without a configuration file to write.
- **The applications you already have.** It does not try to replace your browser, editor or mail. Where KDE Plasma,
  GNOME, Xfce or another desktop is installed too, it opens their settings pages and tools for what it lacks.
- **Windows your way.** They float by default, and can be snapped by hand or laid out by themselves.
- **Showing what .NET can do here.** The libraries underneath, for writing Wayland clients and compositors, are
  usable on their own and do not depend on the desktop.

It is an early release, for people who like to try things. If you need a desktop for work that cannot wait, keep
another one installed beside it: the login screen lets you choose each time.

## What it supports

### Windows

| Feature | How |
|---|---|
| Moving and sizing | By title bar and edges, or anywhere in the window with Super and a mouse button |
| Snapping | Halves and quarters, by dragging to an edge or with Super and the arrows, with the other windows offered for the rest |
| [Tiling](#tiling) | Optional: for every workspace, or only one |
| Workspaces | Nine, with an overview to drag windows between them |
| Switching | Alt+Tab or Super+Tab, with pictures of the windows |
| Places remembered | An application's first window opens where its last one closed |
| X11 programs | Through Xwayland, sharp at larger scales, sharing the clipboard and drag and drop |

### Around the windows

| Feature | How |
|---|---|
| Panel | On any edge: workspaces, open windows, tray icons, sound, Wi-Fi, Bluetooth, battery, clock, notifications |
| Launcher | Type to find an application, with what each is for under its name, including those of other desktops |
| Notifications | With a list of the ones missed, and do not disturb |
| Files | Icons or a list, thumbnails, search, the trash, drives, and icons on the desktop |
| Lock screen | Password by PAM, switching user, shutting down; the screen stays locked if its program fails |
| Screenshots | The screen, a window or a part of it |
| Looks | Light, dark, ten accents or a colour of your own, wallpaper, night light, or a style sheet of your own |
| Accessibility | Screen reader, high contrast, magnifier, sticky keys, on-screen keyboard |

### The computer

| Feature | How |
|---|---|
| Monitors | Several, side by side, each with its own resolution and scale, plugged in and out while running |
| Graphics | Composited on the card on real hardware, or in memory without one |
| Input | Mouse, touchpad gestures, touch (tried only with simulated touches), keyboard layouts, input methods |
| Power | Dark, locked or asleep when left alone; power modes |
| Sharing the screen | In browsers and calls, through `xdg-desktop-portal-wlr` |
| Systems | Packages for Ubuntu 26.04 and Fedora 44, on x86-64 and ARM64 (not yet tried with a monitor on ARM) |

### What it does not do

- The panel is on one monitor only, and monitors can only be side by side.
- Applets made for the panels of GNOME, Xfce and others do not run. Plasma's widgets do, each in its own window.
- Files cannot be dragged out of the file manager into other programs, and desktop icons cannot be placed by hand.
- High dynamic range, variable refresh rates and colour profiles are not supported.
- Every program in the session can take pictures of the screen; there is no asking first.
- Switching user from the lock screen does not work with GDM, the login screen of GNOME.

## Tiling

With tiling on, windows fill the screen side by side, and make room or take it back as others open and close. It is
off until you turn it on.

- **Settings, Windows** turns it on for every workspace, and chooses the layout and the gaps.
- **Super+T** turns it on or off for the workspace you are on, until you log out.

| Layout | How windows are placed |
|---|---|
| Main and stack | The first window at the left, the others above one another beside it |
| Columns | All side by side |
| Grid | As near to equal squares as their number allows |

| Keys | What they do |
|---|---|
| Super+arrow | Go to the next window in that direction, on the next monitor too |
| Super+Shift+arrow | Change places with it, or go to an empty monitor there |
| Super+Ctrl+arrow | Right and Down make the window larger, Left and Up smaller |
| Super+Shift+T | Let the window float, or take it back |
| Super+F | Fill the screen with the window, or put it back |

Super+T, Super+Shift+T and Super+F can be changed under **Settings, Shortcuts**. With the mouse, drag a window by its
title bar onto another to change places with it, or drag an edge between two to size both.

Dialogs, and windows that have only one size, float above the others. Each monitor has its own tiles. While a
workspace is tiled, its windows are not snapped. A program that will not be made as small as its tile reaches over its
neighbour.

In `~/.config/majorsilence/settings` the same choices are:

```ini
tiling = true
# main, columns or grid
tiling.layout = main
# The main window's share of the width, from 20 to 80
tiling.main = 50
# From 0 to 32
tiling.gap = 8
```

## Where it is going

In this order of importance, and without dates:

1. **Dependable every day.** Faults in the lock screen, monitors coming and going, sleep and the applications people
   use most come before anything new.
2. **Monitors.** The panel where you want it, and arrangements other than side by side.
3. **Less work for the same picture.** Drawing only what has changed, to save the battery.
4. **Wider trial.** ARM computers with a monitor, real touch screens, and more graphics cards.
5. **The libraries.** NuGet packages, so that others can build on them.

It is meant to stay small. Mail, browsers, office programs and detailed system settings are left to the applications
that do them well, and a feature has to be worth its memory. What is wanted but not started is in the
[backlog](backlog.md); to ask for something, open an [issue](https://github.com/majorsilence/Majorsilence.Wayland/issues).
