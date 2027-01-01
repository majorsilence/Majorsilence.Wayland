# Benchmarks

What the desktop needs, measured on 31 December 2026 on the code after version 0.2.0 that added tiling.

## Results

| Measurement | Result |
|---|---|
| Size of the program | 30 MB |
| Start, until it answers a client, without the desktop | 22 ms |
| Start, until the panel is up | 135 ms |
| Memory at rest, without the desktop | 25 MB |
| Memory at rest, with the desktop | 95 MB |
| Memory with 20 windows of 640×480 open | 150 MB |
| Processor at rest, without the desktop | 0.02% of one core |
| Processor at rest, with the desktop | 0.1% to 0.2% of one core |
| A question and its answer (round trip) | 14 to 22 µs |
| Opening a window, until it has the keyboard | 2.6 ms (most between 1.6 and 96) |
| Drawing a window of 1920×1000 without pause | 31 frames a second, 16 ms of processor time each |
| Drawing a window of 320×240 without pause | 47 frames a second, 5 ms of processor time each |

"The desktop" is the panel, wallpaper, desktop icons and notifications. Without it, only the compositor runs. Times
are the middle one of 15 starts, 2000 round trips and 20 windows. The whole was run twice: where the two differed by
more than rounding, both are given.

## What the numbers say

- **Most of the memory is the desktop, not the compositor**: 70 of the 95 MB.
- **At rest it does next to nothing.** With the panel up it uses less than a five-hundredth of one core.
- **Drawing in memory is the slow part.** The whole screen is drawn again for every change, so even a small window
  that never stops moving costs 5 ms a frame, and one that fills the screen 16 ms. The next frame then waits
  another 16 ms, which is why the rate stays under 60.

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
