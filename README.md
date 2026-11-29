# Majorsilence.Wayland

A Wayland stack written in C# for Native AOT: a client library, a windowing layer, a
[Majorsilence.Forms](https://forms.majorsilence.com) backend, and later a compositor and desktop shell.
It speaks the Wayland wire protocol itself and does not use libwayland.

**Status: phase 1.** There is a transport, a client connection and typed bindings generated from the
protocol XML, with a sample that shows one window. There is no windowing API yet, and no server side.

Requires 64-bit Linux and the .NET 10 SDK.

```bash
dotnet test -c Release
dotnet run --project samples/Spike              # opens a window; close with Alt+F4
dotnet publish samples/Spike -c Release -r linux-x64 -o publish   # needs clang and zlib1g-dev
build/smoke.sh ./publish/Spike                  # runs it under headless Weston and Sway
```

## Using the bindings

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

Requests are methods and events are C# events. Requests are buffered until `Flush`, `Dispatch` or
`Roundtrip`. One thread owns a connection. Set `WAYLAND_DEBUG=1` to log the traffic.

A file descriptor received in an event belongs to the subscriber, which must close it; with no
subscriber it is closed for you.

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
