# Majorsilence.Wayland.Windowing

Windows on Wayland for .NET: an event loop, windows, popups, keyboard, pointer and touch input, input methods,
clipboard, drag and drop, cursors and scaling. It works with Native AOT.

```csharp
using Majorsilence.Wayland.Windowing;

using var system = WindowSystem.Connect ();
var window = system.CreateToplevel ();
window.Title = "Hello";
window.Render += frame => {
    // Premultiplied BGRA, here all white. This needs AllowUnsafeBlocks in the project.
    unsafe { new Span<byte> ((void*)frame.Pixels, frame.Stride * frame.Height).Fill (0xff); }
};
window.CloseRequested += system.Loop.Stop;
window.Show ();
system.Loop.Run ();
```

One thread creates and uses everything; `EventLoop.Post` is the way in from others. The
[README](https://github.com/majorsilence/Majorsilence.Wayland#windowing) has more, and the
[Demo sample](https://github.com/majorsilence/Majorsilence.Wayland/tree/main/samples/Demo) draws with Skia.

Needs 64-bit Linux, `libwayland-client.so.0` and, for keyboards, `libxkbcommon.so.0`.

This is a preview: names may change between versions.
