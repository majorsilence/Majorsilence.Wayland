# Majorsilence.Wayland

Majorsilence Desktop is a Wayland desktop for Linux, written in C#: compositor, panel, application launcher and lock
screen in one Native AOT program. Underneath it are libraries you can use on their own to write Wayland clients and
compositors in .NET.

![The desktop: a panel along the top, the launcher open, and the Settings window](docs/desktop.png)

## Try it

Download the [latest release](https://github.com/majorsilence/Majorsilence.Wayland/releases/latest), built for
Ubuntu 26.04 and Fedora 44 on x86-64 and ARM64, and follow [Starting it from the login screen](#starting-it-from-the-login-screen).

It is an early release. It has:

- windows with title bars, snapping to halves and quarters, optional tiling, and workspaces;
- a panel with a dock of open windows, tray icons, sound, Wi-Fi, Bluetooth and battery;
- notifications, screenshots, a lock screen, and light, dark and accent colours;
- X11 programs through Xwayland, and screen sharing through `xdg-desktop-portal-wlr`;
- screen reader support, high contrast, sticky keys and an on-screen keyboard.

[The desktop](docs/desktop.md) has the whole list, what it is for, what it does not do and where it is going.
[Benchmarks](docs/benchmarks.md) has what it needs: 81 MB of memory at rest, and 147 ms to start.

What to know first:

- **ARM64** builds are tested on ARM servers, without a screen. They have not been tried with a monitor on an ARM computer.
- **Several monitors** are all on, side by side. Settings chooses the main one, which is at the left with the panel.
- **Touch screens** are supported, but have only been tried with simulated touches.

## The libraries

A Wayland stack written for Native AOT. It runs on the system's libwayland-client and libwayland-server; everything
above that is C#, with no C code of our own. The client side has generated bindings, a windowing layer and a
[Majorsilence.Forms](https://forms.majorsilence.com) backend; the server side has a library to build a compositor on.

| Project | What it is |
|---|---|
| `Majorsilence.Wayland` | Connection and typed protocol classes over libwayland-client |
| `Majorsilence.Wayland.Generator` | Source generator: protocol XML to C# |
| `Majorsilence.Wayland.Windowing` | Event loop, windows, popups, input, input methods, clipboard, drag and drop, cursors, scaling |
| `Majorsilence.Forms.Wayland` | Majorsilence.Forms backend |
| `Majorsilence.Compositor` | Compositor, headless, nested or on hardware (DRM/KMS, libinput and logind): `wl_compositor`, `wl_shm`, `wl_output`, `wl_seat`, subsurfaces, the clipboard and primary selection, drag and drop, idle inhibiting, cursor shapes, window activation and icons, fractional scaling, text input and input methods, title bars (`xdg-decoration`), panels and wallpapers (`layer-shell`), screen capture (`wlr-screencopy`, open to any client), pointer capture and gestures, dialogs that stay over their windows (`xdg-dialog`, `xdg-foreign`), presentation times, idle notification and screen power, colour ramps for night lights, clipboard tools (`ext-data-control`), shortcut inhibiting, GPU buffers (`linux-dmabuf`), X11 programs through `Xwayland` and `xdg-shell` |
| `Majorsilence.Wayland.Server` | The compositor's end of the protocol over libwayland-server: clients, globals, resources, shared memory, timers and descriptors |

## Building from source

Requires 64-bit Linux, the .NET 10 SDK, `libwayland-client.so.0`, for the server library
`libwayland-server.so.0` and, for keyboards, `libxkbcommon.so.0`.

```bash
dotnet test -c Release                            # the dialog tests need dbus-daemon
dotnet run --project samples/Gallery.Wayland      # the Majorsilence.Forms control gallery
dotnet run --project samples/Demo                 # the windowing layer alone
dotnet publish samples/Demo -c Release -r linux-x64 -o publish/demo   # needs clang and zlib1g-dev
# On an ARM64 machine, linux-arm64 in place of linux-x64, here and below.
# The compositor links Skia and HarfBuzz into itself, and so needs libfontconfig-dev and libfreetype-dev too.
build/smoke.sh publish/demo/Demo                  # runs it under headless Weston and Sway
dotnet run --project src/Majorsilence.Compositor -- --nested --socket inner    # our compositor, in a window
WAYLAND_DISPLAY=inner dotnet run --project samples/Demo                        # an application inside it

# On the machine itself: from a text console (Ctrl+Alt+F3, say) after logging in. Ctrl+Alt+Backspace
# leaves it.
# Every connected monitor is on, side by side; the panel is on the leftmost, which Settings chooses.
# Super+Enter opens a terminal, Super+1 to 9 switch workspaces; --help lists the rest.
dotnet run --project src/Majorsilence.Compositor -c Release -- --hardware --run foot

# In a virtual machine, with its own screen and input devices; needs qemu, busybox and foot.
dotnet publish src/Majorsilence.Compositor -c Release -r linux-x64 -o publish/compositor
build/vm/run.sh publish/compositor/Majorsilence.Compositor publish/vm             # pictures land in publish/vm
build/vm/run.sh --logind publish/compositor/Majorsilence.Compositor publish/vm    # with a logind session
build/vm/run.sh --gpu publish/compositor/Majorsilence.Compositor publish/vm       # with a GPU, through virgl
```

## The desktop

The compositor, a wallpaper, a panel with a clock and a launcher for the installed applications are one
Native AOT program. The panel and the rest are `Majorsilence.Shell`, written in Majorsilence.Forms, running on
a thread of its own.

```sh
dotnet publish src/Majorsilence.Compositor -c Release -r linux-x64 -o publish/compositor
publish/compositor/Majorsilence.Compositor --nested      # in a window
publish/compositor/Majorsilence.Compositor --hardware    # from a text console
```

It needs `libicu`, as the desktop distributions have it, for the clock and names in your language.
The panel has a button for each workspace and each window on it, to switch with the mouse.
The panel has buttons for sound, Wi-Fi and Bluetooth where the machine has them, by way of `wpctl`, `nmcli`
and `bluetoothctl`: a volume slider (the wheel over the button works too), the networks to join, and the
paired devices to connect. Pairing something new is left to the Bluetooth settings program, if one is there.

On a laptop with `--hardware`, the volume and microphone keys work through PipeWire's `wpctl` and the brightness
keys through logind, the panel shows the battery, and the screen is locked before the machine sleeps
(`--no-lock-on-suspend` turns that off). `loginctl lock-session` locks it too.
`--no-desktop` leaves the panel and wallpaper out, and `--desktop-only` shows them on another compositor that
has the layer shell.
With `--hardware` the play, pause, next and previous keys go to whichever music or video player is playing, or
last was (MPRIS, which browsers and most players speak).

The grid button opens the launcher: type to narrow the list, Enter to start, Escape to close. The power button
offers **Lock**, **Sleep**, **Log out**, **Restart** and **Shut down**; the last three ask to be chosen a second
time, and sleeping, restarting and shutting down are offered only with `--hardware`. Logging out asks the
windows to close first. If one stays open, to ask about unsaved work perhaps, the session stays too, and
logging out again ends it regardless.

The screen is locked until your password is typed; `Majorsilence.Compositor --lock` does the same from a
script. The password is checked by PAM, with the rules in `/etc/pam.d/majorsilence-lock` if there is such a
file and those for `login` otherwise. Should the lock program ever die, the screen stays locked: from
another console, run `WAYLAND_DISPLAY=wayland-0 Majorsilence.Compositor --lock` (with the compositor's socket
name) and type the password into the new one.

On hardware the lock screen also has **Switch user**, which goes to the login screen and leaves your session
locked, and **Shut down**, which asks to be chosen a second time. Switching needs a login screen that can do it
(SDDM and LightDM can; GDM is not supported yet), and is not shown otherwise. Shutting down is refused while
someone else is logged in, if the system wants an administrator for that.

`--wallpaper IMAGE` or `--color RRGGBB` changes the background. Applications that need a terminal are
started in `$TERMINAL`, or `foot`, or the terminal of the desktop whose tools are used (below).

### With KDE, GNOME, Xfce and others

This desktop is small and leaves much to the programs of the larger ones. Where KDE Plasma, GNOME, Xfce, MATE,
Cinnamon, LXQt, Budgie, COSMIC or Pantheon is installed too, it uses theirs:

- **Settings, Apps** has buttons for their settings and tools: networks, printers, users, online accounts, date and
  time, disks, software and so on. What the chosen desktop lacks comes from another that is installed, or from
  programs that belong to none, such as `pavucontrol` and `system-config-printer`.
- **The sound, Wi-Fi and Bluetooth menus** open their pages for the rest.
- **The launcher** shows the applications they keep to themselves, such as KDE's Info Center or GNOME's Terminal.
- **Plasma's widgets** (sticky notes, a timer, processor use, media player) are in the launcher as "Timer (widget)"
  and the like, each in a window of its own. The applets of the other desktops run only in those desktops' panels.
- **KDE's programs** follow light and dark, unless you have picked a colour scheme that is not one of Breeze's own
  two. That is KDE's own setting, so a Plasma session on the same account will see it too. They also get KDE's icons
  and file chooser, and "Open With" finds your applications.

With several installed, it is the one whose file manager opens your folders, until you choose under **Use those of**.
The terminal, and KDE's look in its programs, change with the next login. Their pages for displays, shortcuts, window
effects and panels act on their own desktops, not on this one.

### Looks

The panel, menus, notifications and lock screen are styled by
[`Theme.css`](src/Majorsilence.Shell/Theme.css). Rules of your own in `~/.config/majorsilence/theme.css` are
applied over it, in the [CSS that Majorsilence.Forms understands](https://github.com/majorsilence/Majorsilence.Forms/blob/main/docs/theming.md).

The settings choose light, dark or the system's own, and an accent colour, which can be any you pick (it is lightened or
darkened where it would be hard to see, and GNOME's programs get the nearest of theirs); they apply at once to the desktop,
the title bars and the wallpaper. They are also written to GNOME's `color-scheme` and `accent-color`, so that
GTK applications and browsers follow, which a GNOME session on the same account will see too.
The compositor rounds the corners of the windows it frames and gives them shadows, and new windows fade in;
`--no-effects` turns that off.

A form becomes part of the desktop with `WaylandApplication.ShowAsLayer (form, options)`.

## Everyday things

- **Drag and drop** between applications; Escape gives a drag up.
- **Minimize** from a title bar, the window's button on the panel, or Super+H. Its panel button, or Super+Tab,
  brings it back.
- **Left alone**, on hardware, the screen goes dark after 5 minutes and locks after 10. `--blank-after` and
  `--lock-after` take other numbers of minutes, 0 for never. A video player that asks (`idle-inhibit`) holds
  both off.
- **Notifications** appear in the top right corner, unless another desktop on the same session bus has them. Those
  left unanswered are kept behind the panel's bell until you log out. **Do not disturb**, there too, sends all but
  urgent ones straight to that list.
- **Tray icons** of programs such as Flameshot are shown on the panel. A click does what the program makes it
  do, and a right click opens its menu. Icons that exist only as SVG files are shown as their initial.
- **Settings**, from the power button's menu or Super+comma: put the panel on any edge of the screen, change
  its size and opacity, let it float clear of the edges, and choose the shortcut keys. They are kept in
  `~/.config/majorsilence/settings`.
- **Night light** warms the screen's colours, always or from 20:00 to 07:00. Screenshots keep their true
  colours. A program such as `wlsunset` takes over from it for as long as it runs. On hardware only.
- **Power mode** chooses between power saver, balanced and performance, where `power-profiles-daemon` runs.
- **High contrast** is black and white with every control outlined, and tells GNOME applications the same.
- **On-screen keyboard:** turn its button on in Settings. It types into whichever window you were in, in your
  keyboard layout; Shift, Ctrl, Alt and Super hold for the next key. The lock screen has one too, behind the
  keyboard button under the password box. Both work by click
  or by touch.
- **Touch screens:** applications that understand touch get it, and can be moved by their own header bars; on
  title bars and in other programs one finger is the mouse. A second screen's touch and dragging files between
  applications by finger are not handled.
- **Shortcuts** include Super+A for the launcher, Super+L to lock and Super+C for the calendar.
- **The clock** opens your calendar application: the one set for `text/calendar`
  (`xdg-mime default org.gnome.Calendar.desktop text/calendar`), or the command you give in Settings. With
  neither, the click opens Settings.
- **Screen sharing** in browsers and video calls goes through `xdg-desktop-portal-wlr`
  (`sudo apt install xdg-desktop-portal-wlr pipewire`); the installed session is set up for it.
- **Games, virtual machines and remote desktops** can capture the mouse and be given the Super shortcuts;
  Super+Shift+Escape takes the shortcuts back.
- **Touchpad:** pinching zooms where an application supports it, and a three-finger swipe to the side changes
  workspace.
- **Switching windows:** hold Alt or Super and press Tab to see them side by side; let go on the one you want.
- **Workspaces:** Super+W shows them all; click a window or a workspace to go there, or drag a window to another
  workspace or monitor.
- **Window places:** an application's first window opens where, and as large as, its last one was closed (X11
  programs: where).
- **Wallpaper:** Settings shows the pictures in `Pictures/Wallpapers`, your pictures folder and the system's
  backgrounds; click one.
- **Files:** the launcher's Files, or `Majorsilence.Compositor --files [FOLDER]`, is the desktop's own file manager:
  icons or a list, picture thumbnails, places and drives at the side, search in the folders inside (Ctrl+F), hidden
  files (Ctrl+H), a path to click or type (Ctrl+L), and copying to and from other programs. Deleted files go to the
  same trash the other desktops use, and nothing copied or moved writes over what is there. It opens folders in this
  session until you choose another under **Default apps**.
- **Desktop icons:** your home, the trash and what is in your Desktop folder are over the wallpaper, down the left.
  Settings, under Appearance, turns them off. A program's file from elsewhere is started only once you allow it.
- **Resolution and size:** on hardware, Settings changes the resolution, the refresh rate and how large everything is,
  for each monitor, and remembers them for when it is plugged in again. A new resolution goes back after 15 seconds
  unless you keep it.
- **Bluetooth:** the panel's Bluetooth menu connects paired devices and pairs new ones, asking for or showing a code
  where the device wants one.
- **Default apps:** Settings chooses the web browser, file manager, mail and calendar programs.
- **Welcome:** the first start shows the keys worth knowing and offers light or dark and an accent colour.
- **Sound:** the panel's sound menu has the volume and, where there is more than one, which output and microphone to use.
- **Sleep:** on hardware a laptop left alone on its battery sleeps after 20 minutes; plugged in it does not.
  Settings changes either. Playing music or video holds it off.
- **Copy and paste:** what is copied stays when the program it came from is closed (text, links, files and pictures,
  up to 16 MB). What password managers mark as secret goes with them.
- **Helpers from elsewhere:** `swayidle`, night lights such as `wlsunset` and `gammastep`, and clipboard history
  tools that speak `ext-data-control` work with it.
- **Print Screen** saves the screen to `Pictures/Screenshots`; with Alt, only the active window. With Shift the screen
  holds still while you drag out the part to keep, which is saved and copied too (Escape gives up).
- **Keyboard and touchpad:** the layout is the system's (`/etc/default/keyboard`) unless `--keyboard-layout`
  names others, such as `us,de`, switched with Super+Space. Also `--keyboard-variant`, `--keyboard-options`,
  `--natural-scroll`, `--no-tap` and `--pointer-speed`. These apply on hardware.

Right-clicking a window's icon in the panel offers to minimize, close or force close it, and a tray icon's
menu ends with the same two ways of closing its program. Forcing loses whatever was not saved, and asks first.

## Snapping windows

Drag a window by its title bar to the side of the screen for half of it, into a corner for a quarter, or to
the top to maximize it. The other open windows are then shown in the room that is left: click one to put it
there, or press Escape. Dragging a snapped window away gives it back its size. Super with the arrow keys
does the same. Double-clicking a title bar maximizes a window, or puts it back.

## Tiling

Windows can also lay themselves out to fill the screen as they open and close. This is off until you turn it on, for
every workspace under **Settings, Windows**, or for the one you are on with Super+T. Super with the arrows then goes
from window to window, with Shift moves the window and with Ctrl sizes it. [The desktop](docs/desktop.md#tiling)
has the layouts and the rest of the keys.

## Passwords, the battery and autostart

Anything that needs an administrator, such as `pkexec`, asks for the password in a box over the desktop. A
notification says when the battery is down to 15% and again at 5%. Programs listed in `/etc/xdg/autostart` and
`~/.config/autostart` are started when you log in. A USB stick or memory card is mounted when it is plugged in
and gets an icon on the panel, to open it or eject it. The volume and brightness keys show where the level now
is.

The settings window (`Super+,`) also sets how large everything is drawn, when the screen goes dark and locks,
the pointer's speed, tapping and scrolling, and the keyboard's layouts. What you change there takes the place of
the options the session was started with; what you leave alone keeps to them.

## Accessibility

`Super+=` and `Super+-` magnify the screen about the pointer. Sticky keys, and a larger size for everything, are
in the settings. `Super+Alt+S` turns the screen reader on and off. The panel, menus, settings and password
boxes describe themselves to it (AT-SPI); what is typed where there is a password is never described.


The screen reader Orca can use its keyboard commands: the compositor offers it the keyboard over D-Bus
(`org.freedesktop.a11y.KeyboardMonitor`, as GNOME does). Start it with `orca`. It hears nothing while the screen
is locked.

## Starting it from the login screen

From a [release](https://github.com/majorsilence/Majorsilence.Wayland/releases), nothing needs building. Install the
package for your system, which brings what it uses with it. On ARM64 they end in `_arm64.deb` and `.aarch64.rpm`:

```sh
sudo apt install ./majorsilence-desktop_*_amd64.deb      # Ubuntu 26.04
sudo dnf install ./majorsilence-desktop-*.x86_64.rpm     # Fedora 44
```

Or, on Ubuntu, without a package: install what it uses, unpack the download and run its script:

```sh
sudo apt install libwayland-server0 libwayland-client0 libxkbcommon0 xkb-data libinput10 libgbm1 libegl1 \
    libgles2 libpam0g libfontconfig1 libcairo2 librsvg2-2 libxcb1 libxcb-composite0 libxcb-xfixes0 libicu78 \
    libssl3t64 xwayland xdg-utils dbus dbus-user-session
tar xf majorsilence-desktop-*-linux-*.tar.gz
./majorsilence-desktop-*-linux-*/install-session.sh
```

From a source checkout:

```sh
./build/install-session.sh              # builds, then asks for sudo to copy
```

Log out, pick your name, choose **Majorsilence** with the gear at the bottom right, and sign in. Options go
in `~/.config/majorsilence/session-options`, one to a line, such as `--scale 1.25` or `--natural-scroll`. The log is
`~/.local/state/majorsilence/session.log`. Ctrl+Alt+Backspace ends the session. Run the script again to
update, or with `--uninstall` to remove it.

## Larger text, and other scripts

`--scale 1.25` (or any value from 1 to 4) makes everything larger. Applications that know fractional
scaling draw at exactly that size and stay sharp.

To compose text, such as Chinese or Japanese, name an input method that speaks `input-method-v2`. With
IBus:

```sh
... --input-method "ibus-daemon --panel '/usr/libexec/ibus-ui-gtk3 --enable-wayland-im'"
```

An input method sees everything typed, except on the lock screen, so none can connect unless this is given.
While it is, any program in the session could connect in its place if the input method were not running.

## Programs that draw on the GPU

With a render node (`/dev/dri/renderD*`) and Mesa's GBM, EGL and OpenGL ES libraries, the compositor offers
`linux-dmabuf`, so OpenGL and Vulkan programs draw on the graphics card. Each frame they hand over is copied
back once and composited in memory like any other.

On hardware (`--hardware`, `--direct`) the card that drives the monitor also does the compositing, and the
display controller shows its buffers directly: nothing is copied through the processor. Without such a card,
and in the headless and nested modes, the picture is drawn in memory, and there only what has changed. A window is always composited, even one
that fills the screen.

`--no-gpu` turns all of this off, and programs then draw in software. This is about programs using the system's own Wayland libraries; the windowing layer here draws
into shared memory.

## X11 programs

Programs that speak only X11, Steam among them, work where `Xwayland` is installed (`sudo apt install
xwayland`). The compositor takes a display number when it starts, sets `DISPLAY` for what it runs, and starts
`Xwayland` when the first program connects. Their windows are managed like any other, with the same title bars,
snapping and workspaces, and the clipboard and middle-click paste are shared with them.

What is dragged in an X11 program can be dropped on the others, and the other way round.

Where everything is drawn larger (125%, say), X11 programs are given the screen's own pixels, so they stay sharp,
and are told the scale as `Xft.dpi`. Text follows it in most toolkits; a program that ignores it looks small. Turning
off "Sharp X11 programs" in Settings has them stretched instead: the right size, but soft.

## Majorsilence.Forms

```csharp
WaylandApplication.Use ();                  // before creating any window
Application.Run (new MainForm ());
```

The backend builds against a `Majorsilence.Forms` checkout beside this repository (or wherever
`MajorsilenceFormsRoot` points), and falls back to the NuGet package. It uses internal members of the core,
so `Majorsilence.Forms` must list `Majorsilence.Forms.Wayland` (and, for the tests,
`Majorsilence.Forms.Wayland.Tests`) in `InternalsVisibleTo`, and `Majorsilence.Forms.Drawing.Common` must
list `Majorsilence.Forms.Wayland`: the released packages do from 26.13.0. The sample gallery still needs the
checkout.

What behaves differently from a desktop with global window positions:

| Forms | On this backend |
|---|---|
| `Location`, screen coordinates | Made up: a window is wherever it was last put. Popups are placed relative to their parent. |
| `Topmost`, `ShowInTaskbar` | Stored, no effect |
| Window icon | Shown where the compositor has `xdg-toplevel-icon`; GNOME uses the `.desktop` file's instead |
| `Activate` | A request the compositor may refuse, typically unless it follows the user's input here |
| Restoring a minimized window | Not possible |
| Clipboard | Text only. Reachable while the application has the keyboard; what it copied may go when it exits |
| File and folder dialogs | The desktop's own, through `xdg-desktop-portal`; cancelled if none is installed or running |
| Screen working area | Same as the screen bounds |
| Drag and drop | Files and text can be dragged in from other applications; nothing can be dragged out to them |
| Input methods | Text being composed is drawn by the backend over the caret. Surrounding text is not shared with the input method |
| Touch | The first finger acts as the left button |

## Windowing

```csharp
using var system = WindowSystem.Connect ();
var window = system.CreateToplevel ();
window.Title = "Hello";
window.Render += frame => { /* draw premultiplied BGRA into frame.Pixels */ };
window.CloseRequested += system.Loop.Stop;
window.Show ();
system.Loop.Run ();
```

- One thread creates and uses everything; `EventLoop.Post` is the way in from others.
- Sizes and pointer positions are logical units; `Frame` is in physical pixels at `Frame.Scale`.
- Draw the whole frame each time; buffers are reused without their old contents being meaningful.
- GNOME draws no title bars for applications, so a basic one (no title text) is drawn here. Set
  `Decorations = DecorationMode.None` to draw your own.
- Wayland does not let an application position its windows or restore a minimized one.
- `system.Clipboard` gets and sets text. Wayland allows that only while the application has the keyboard.
- Handle `DragOver` and `Dropped` to take drags from other applications.
- For input methods, call `StartTextInput` while a field is being edited and handle `TextCommitted` and
  `PreeditChanged`.

## Bindings

```csharp
using var connection = WaylandConnection.Connect ();
var registry = connection.Display.GetRegistry ();
(uint Name, uint Version) found = default;
registry.Global += (name, iface, version) => {
    if (iface == WlCompositor.InterfaceName)
        found = (name, version);
};
connection.Roundtrip ();

var compositor = registry.Bind<WlCompositor> (found.Name, Math.Min (found.Version, WlCompositor.InterfaceVersion));
var surface = compositor.CreateSurface ();
```

Requests are methods and events are C# events. An exception thrown by a handler comes out of `Dispatch`.
A file descriptor received in an event belongs to the subscriber, which must close it; with no subscriber
it is closed for you. `WaylandConnection.Handle` and `WaylandProxy.Handle` are the native pointers, for
EGL or Vulkan. `WAYLAND_DEBUG=1` logs the traffic.

## Adding a protocol

The bindings in this library come from `protocols/`. To generate more into your own project:

```xml
<ItemGroup>
  <ProjectReference Include="path/to/Majorsilence.Wayland.csproj" />
  <ProjectReference Include="path/to/Majorsilence.Wayland.Generator.csproj"
                    OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
  <WaylandProtocol Include="my-protocol.xml" />
</ItemGroup>
<Import Project="path/to/Majorsilence.Wayland.Generator.targets" />
```

Generated types are in `Majorsilence.Wayland.Protocols`.

These are client classes. For the ones a compositor uses, add `WaylandRole="Server"` (or `"Both"`) to the
`WaylandProtocol` item and reference `Majorsilence.Wayland.Server`. They are in
`Majorsilence.Wayland.Server.Protocols`.

## Releasing

A tag starting with `v` on a commit of `main`, such as `v0.1.0`, builds the desktop and drafts a release with
the downloads for x86-64 and ARM64 and their checksums. Nothing is public until the draft is published on GitHub.
Make the tag on a merge commit, which GitHub has signed, so that it shows as verified.

Before drafting, `build/clean-check.sh` runs each download on a bare system: the `.tar.gz` on Ubuntu with only the
packages this README lists, the `.deb` on Ubuntu and the `.rpm` on Fedora with only what they ask for. It stops the
release if the desktop does not stay up or a library it may later need is missing.

Publishing the draft also puts `Majorsilence.Wayland`, `Majorsilence.Wayland.Windowing` and
`Majorsilence.Forms.Wayland` on nuget.org, as a preview of the same version: `v0.3.0` gives `0.3.0-preview`.
`.github/workflows/publish-nuget.yml` says what has to be set up there first. `build/pack-nuget.sh 0.0.0-test` makes
the packages, and `build/check-nuget.sh 0.0.0-test` builds and runs the samples with them; CI does both.
