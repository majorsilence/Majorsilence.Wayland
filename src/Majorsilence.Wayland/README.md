# Majorsilence.Wayland

Wayland client bindings for .NET: a connection, and typed classes for the core protocol and the common extensions,
over the system's own libwayland-client. They work with Native AOT.

```csharp
using Majorsilence.Wayland;
```

To open windows, use [Majorsilence.Wayland.Windowing](https://www.nuget.org/packages/Majorsilence.Wayland.Windowing),
which is built on this. The [Spike sample](https://github.com/majorsilence/Majorsilence.Wayland/tree/main/samples/Spike)
opens one with the bindings alone.

Needs 64-bit Linux and `libwayland-client.so.0`, which desktops with Wayland have (`libwayland-client0` on Ubuntu,
`libwayland-client` on Fedora).

This is a preview: names may change between versions. The protocol definitions the classes are generated from are in
the package's `protocols` folder, each with its own copyright notice.
