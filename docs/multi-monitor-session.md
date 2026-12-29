# Session instructions: multiple monitors

For picking this work up in a new session, on a computer with more than one monitor. Delete this file in the pull
request that finishes the work.

## Where things stand

Aimed at v0.2.0. Everything else planned for it is merged: daily-use gaps, window handling, setup from the
desktop, `.deb` and `.rpm` packages, and the first-run welcome. The latest published release is v0.1.0.

**Every connected monitor is on.** Steps 1 to 4 below are done, and checked in the virtual machine: each monitor has
its own picture, the pointer and windows cross between them, monitors come and go, and all of them are locked. The
panel and overlays are on the main screen, which is the leftmost.

Still to do:

- Settings chooses the main monitor (`screen.order`), which is always at the left with the panel. The panel elsewhere,
  or one above another, cannot be chosen. Scale is the same on all, and one monitor's resolution is remembered.
- A laptop's own screen stays on with the lid closed.
- The switcher and overview show on the main screen only, the overview without other screens' windows. The settings'
  resolution is the main screen's.
- X11 programs with screens of different scales. Nested mode shows the first screen only.
- Every screen is drawn again when anything changes on any.

## What to build

- Every connected monitor on at once.
- Arrangement and scale per screen, in Settings, and remembered.
- A panel on each screen or on the main one only.
- Windows move between screens; unplugging a monitor moves its windows back.

## Setting up

```sh
sudo apt install clang zlib1g-dev libfontconfig-dev libfreetype-dev
git clone https://github.com/majorsilence/Majorsilence.Wayland.git
cd Majorsilence.Wayland
build/checkout-forms.sh ../Majorsilence.Forms     # unless a checkout is already beside this one
dotnet test -c Release                            # needs the .NET 10 SDK
```

The libraries needed to run are listed in the README under "Starting it from the login screen".
`./build/install-session.sh` builds and installs the desktop; log out and pick **Majorsilence** to use it. The log
is `~/.local/state/majorsilence/session.log`. Install it first and note how the two monitors behave before changing
anything.

## Suggested order

One pull request each, so that the desktop keeps working on one screen after every step.

1. **Model and protocol.** Done, but for X11 and which screen a frame was shown on (`Presentation.cs`). Add and remove `Output`s in `Compositor`, one `wl_output` global for each, their
   `Location`s side by side, surfaces entering and leaving them. Test with a headless compositor given two.
2. **Drawing.** A picture per screen, each at its own scale, in `Compositor.cs`, the wallpaper and nested mode.
   The pointer must cross between screens.
3. **Hardware.** `DrmDisplay` drives one connector and one CRTC; it needs one of each per monitor, page flips
   handled for each, and hotplug adding and removing them (`HardwareBackend.Rescan`). Input devices are sized to
   the single output (`InputDevices.Resize`). Not before the lock screen of step 4: the shell's locker makes a lock
   surface for every output, and the compositor ends a client that makes a second one.
4. **Shell surfaces.** Layer surfaces ignore which output they ask for (`Layers.cs` arranges everything on the
   first); the lock screen needs a surface on every output before anything is shown unlocked; the panel.
5. **Everything else on the first screen only:** screen capture and screenshots, the switcher and overview, area
   selection, X11 (`XWaylandShell.cs`), screen modes, night colour and blanking.
6. **Settings:** arrangement and scale per screen.

`grep -rn PrimaryOutput src` finds what still assumes the first screen. Two things to check once there are two:

- `Toplevel.Home` goes by a window's top left corner, so one straddling two screens, or dragged to snap at the
  boundary between them, may be given the wrong one.
- `Compositor.PrimaryOutput.WorkArea` is the only work area that panels reduce.

The lock screen is the part where a mistake matters most: no screen may show the session while it is locked,
including one plugged in during the lock.

## Testing

- Tests in the style of `tests/Majorsilence.Compositor.Tests` (`CompositorHost`). Run the whole suite, and publish
  with `dotnet publish src/Majorsilence.Compositor -c Release -r linux-x64` with no `IL` warnings.
- `build/vm/run.sh` boots a virtual machine that runs the compositor on an emulated card, already given two
  outputs (`max_outputs=2`) though only the first is looked at. It can be extended to check two screens without
  touching the real ones.
- Real monitors for the final check: plug and unplug, suspend and resume, lid closed with an external monitor,
  mixed scales.

## Working rules

- A session may be running inside the Majorsilence desktop itself. Do not kill or stop a compositor you did not
  start; test compositors use a private `XDG_RUNTIME_DIR`. `sudo` needs a password, so ask for it to be run.
- Work on a branch, commit, report, and ask before pushing, opening a pull request or merging. Check `main`'s CI
  after a merge.
- No "Co-Authored-By", "Generated with" or other mention of an assistant in commit or pull request messages.
- Release tags must show as verified: tag a merge commit GitHub has signed (see the README, "Releasing").
- Code style: a space before parentheses, block-scoped namespaces, comments that say why, XML docs with all
  `<param>`s or none, warnings are errors in Release, test names are sentences.
- A rare abort of a test run (exit 134) is a .NET runtime problem on Ubuntu, not the code's: run it again.
