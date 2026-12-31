# Majorsilence.Forms.Wayland

Runs [Majorsilence.Forms](https://forms.majorsilence.com) applications directly on Wayland, without X11. It works with
Native AOT.

```csharp
using Majorsilence.Forms;
using Majorsilence.Forms.Wayland;

WaylandApplication.Use ();                  // before creating any window
Application.Run (new Form { Text = "Hello" });
```

Wayland does not let an application place its own windows, among
[other differences](https://github.com/majorsilence/Majorsilence.Wayland#majorsilenceforms).

Each version works with exactly one version of Majorsilence.Forms, which it brings with it. If your project names a
version of Majorsilence.Forms too, it has to be that one.

Needs 64-bit Linux, `libwayland-client.so.0`, `libxkbcommon.so.0`, `libfontconfig.so.1` and OpenSSL 3
(`libssl.so.3`).

This is a preview: names may change between versions.
