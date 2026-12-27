# Vendored protocol definitions

Unmodified copies. Each file carries its own copyright and permission notice (MIT style).

| Files | Source |
|---|---|
| `wayland.xml` | wayland 1.24.0 |
| `wlr-layer-shell-unstable-v1.xml`, `wlr-screencopy-unstable-v1.xml` | [wlr-protocols](https://gitlab.freedesktop.org/wlroots/wlr-protocols), `unstable/` |
| `input-method-unstable-v2.xml`, `virtual-keyboard-unstable-v1.xml` | [wlroots](https://gitlab.freedesktop.org/wlroots/wlroots) 0.19.0, `protocol/` |
| `wlr-gamma-control-unstable-v1.xml`, `wlr-output-power-management-unstable-v1.xml` | [wlr-protocols](https://gitlab.freedesktop.org/wlroots/wlr-protocols), `unstable/` |
| `presentation-time.xml`, `pointer-constraints-unstable-v1.xml`, `relative-pointer-unstable-v1.xml`, `pointer-gestures-unstable-v1.xml`, `keyboard-shortcuts-inhibit-unstable-v1.xml`, `ext-data-control-v1.xml`, `ext-idle-notify-v1.xml` | wayland-protocols, as in the GNOME 51 flatpak runtime |
| `idle-inhibit-unstable-v1.xml` | wayland-protocols, as in the GNOME 51 flatpak runtime |
| `xwayland-shell-v1.xml` | wayland-protocols, as in the GNOME 46 snap |
| everything else | wayland-protocols 1.47 |

Copied from the Ubuntu 26.04 packages `libwayland-dev` and `wayland-protocols`. To update, copy the newer
files over these and rebuild; the source generator does the rest.
