# Majorsilence.Wayland

A Wayland stack written in C# for Native AOT: a client library, a windowing layer, a
[Majorsilence.Forms](https://forms.majorsilence.com) backend, and later a compositor and desktop shell.
It speaks the Wayland wire protocol itself and does not use libwayland.

**Status: phase 0.** There is a transport (socket, file descriptor passing, shared memory, message
codec) and a spike that shows one window. There are no generated protocol bindings or windowing API yet.

Requires 64-bit Linux and the .NET 10 SDK.

```bash
dotnet test -c Release
dotnet run --project samples/Spike              # opens a window; close with Alt+F4
dotnet publish samples/Spike -c Release -r linux-x64 -o publish   # needs clang and zlib1g-dev
./publish/Spike -smoke                          # exits 0 once a frame has been presented
```
