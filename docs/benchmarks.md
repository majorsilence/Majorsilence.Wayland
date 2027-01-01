# Benchmarks

What the desktop needs, measured on 1 January 2027 on the code after version 0.2.0 that draws only what has changed.

## Results

| Measurement | Result |
|---|---|
| Size of the program | 30 MB |
| Start, until it answers a client, without the desktop | 22 ms |
| Start, until the panel is up | 147 ms |
| Memory at rest, without the desktop | 25 MB |
| Memory at rest, with the desktop | 81 MB |
| Memory with 20 windows of 640×480 open | 141 MB |
| Processor at rest, without the desktop | 0.02% of one core |
| Processor at rest, with the desktop | 0.1% of one core |
| A question and its answer (round trip) | 16 to 18 µs |
| Opening a window, until it has the keyboard | 3.2 ms (most between 2.8 and 85) |
| Drawing a window of 1920×1000 without pause | 60 frames a second, 9 ms of processor time each |
| Drawing a window of 320×240 without pause | 60 frames a second, 0.4 ms of processor time each |

"The desktop" is the panel, wallpaper, desktop icons and notifications. Without it, only the compositor runs. Times
are the middle one of 15 starts (45 for the panel), 2000 round trips and 20 windows. The whole was run twice: where the two differed by
more than rounding, both are given.

## What the numbers say

- **Most of the memory is the desktop, not the compositor**: 56 of the 81 MB. Some 26 MB of the whole is the program
  file itself, which the system can drop and read again when it needs the room.
- **At rest it does next to nothing.** With the panel up it uses less than a five-hundredth of one core.
- **A small change costs little.** Only what has changed is drawn again, and not where another window hides it. A
  window that fills the screen and changes all over, all the time, is the most there can be: 9 ms of every 16.

## Before only changes were drawn

Until then every change had the whole screen drawn again, and the next frame waited from the end of the last. On the
same computer:

| Measurement | Before | Now |
|---|---|---|
| Drawing a window of 320×240 without pause | 47 frames a second, 5 ms each | 60 frames a second, 0.4 ms each |
| Drawing a window of 1920×1000 without pause | 31 frames a second, 16 ms each | 60 frames a second, 9 ms each |
| Memory at rest, with the desktop | 95 MB | 81 MB |
| Start, until the panel is up | 136 ms | 147 ms |

The memory is what large pictures left behind when they were let go, which now goes back to the system at once. That
is the likely reason for the slower start.

## What they do not say

- **Nothing here was measured on a monitor.** These runs drew in memory with the graphics card turned off
  (`--no-gpu`), as a virtual machine or a computer without a usable card would. On real hardware the card draws and
  the monitor sets the pace, so the two drawing results do not apply there. That has not been measured yet.
- **They are not a comparison.** No other desktop was measured.
- **Memory** is the proportional set size of the desktop's own process. Applications, Xwayland and the lock screen
  are programs of their own and come on top.

## How they were made

On an AMD Ryzen 5 3600 (6 cores, 12 threads) with 32 GB of memory and Linux 7.0, at 1920×1080 and a scale of 1, with
an ordinary session running beside it. To measure your own build:

```sh
dotnet publish src/Majorsilence.Compositor -c Release -r linux-x64 -o publish/compositor
dotnet run --project samples/Benchmark -c Release -- publish/compositor/Majorsilence.Compositor
```

It takes about a minute, needs `dbus-daemon`, and prints the table above. Each measurement starts a compositor without
a screen, in a home folder and on a session bus of its own, so it can be run from inside any desktop. Close what is
busy first: the times are only as steady as the computer is quiet.
