# Vendored protocol definitions

Unmodified copies. Each file carries its own copyright and permission notice (MIT style).

| Files | Source |
|---|---|
| `wayland.xml` | wayland 1.24.0 |
| `wlr-layer-shell-unstable-v1.xml`, `wlr-screencopy-unstable-v1.xml` | [wlr-protocols](https://gitlab.freedesktop.org/wlroots/wlr-protocols), `unstable/` |
| `input-method-unstable-v2.xml`, `virtual-keyboard-unstable-v1.xml` | [wlroots](https://gitlab.freedesktop.org/wlroots/wlroots) 0.19.0, `protocol/` |
| `idle-inhibit-unstable-v1.xml` | wayland-protocols, as in the GNOME 51 flatpak runtime |
| everything else | wayland-protocols 1.47 |

Copied from the Ubuntu 26.04 packages `libwayland-dev` and `wayland-protocols`. To update, copy the newer
files over these and rebuild; the source generator does the rest.
