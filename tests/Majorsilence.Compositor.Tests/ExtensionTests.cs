using System.Runtime.InteropServices;
using System.Diagnostics;
using System.Drawing;
using Majorsilence.Wayland;
using Majorsilence.Wayland.Protocols;
using Majorsilence.Wayland.Windowing;
using Microsoft.Win32.SafeHandles;
using SkiaSharp;
using Xunit;

namespace Majorsilence.Compositor.Tests
{
    using Toplevel = Majorsilence.Wayland.Windowing.Toplevel;

    // The extensions beyond what a window needs, each asked for as a program would.
    public sealed class ExtensionTests : IDisposable
    {
        private const uint Left = 0x110, Super = 64, Shift = 1, Escape = 1, Q = 16;

        private readonly CompositorHost _host = new ();
        private readonly WindowSystem _system;
        private readonly WlRegistry _registry;
        private readonly Dictionary<string, uint> _names = new ();
        private readonly WlSeat _seat;

        public ExtensionTests ()
        {
            _system = _host.ConnectWindows ();
            _registry = _system.Connection.Display.GetRegistry ();
            _registry.Global += (name, iface, _) => _names[iface] = name;
            _system.Connection.Roundtrip ();
            _seat = _registry.Bind<WlSeat> (_names["wl_seat"], 8);
        }

        public void Dispose ()
        {
            var failures = _host.Failures.ToArray ();
            _host.Dispose ();
            Assert.Empty (failures);
        }

        private void Until (Func<bool> condition)
        {
            var clock = Stopwatch.StartNew ();
            while (!condition ()) {
                Assert.True (clock.Elapsed < TimeSpan.FromSeconds (5), "Timed out.");
                _system.Loop.RunOnce (10);
            }
        }

        private void Settle () => _system.Connection.Roundtrip ();

        private unsafe Toplevel Window (int width = 200, int height = 120, Toplevel? parent = null, bool modal = false)
        {
            var window = _system.CreateToplevel ();
            window.Decorations = DecorationMode.None;
            window.Size = new Size (width, height);
            window.Parent = parent;
            window.Modal = modal;
            window.Render += frame => {
                for (var y = 0; y < frame.Height; y++)
                    new Span<uint> ((void*) (frame.Pixels + y * frame.Stride), frame.Width).Fill ((uint) SKColors.Red);
            };
            window.Show ();
            Until (() => _host.Invoke (() => _host.Compositor.Toplevels.Any (t => t.Geometry.Width == width)));
            Settle ();
            return window;
        }

        private void MoveTo (double x, double y) => _host.Do (compositor => compositor.Seat.PointerMoved (x, y));

        [Fact]
        public void ALockedPointerStaysPutAndTellsHowFarItWouldHaveGone ()
        {
            var window = Window ();
            var pointer = _seat.GetPointer ();
            var moved = new List<(double X, double Y)> ();
            _registry.Bind<ZwpRelativePointerManagerV1> (_names["zwp_relative_pointer_manager_v1"], 1)
                .GetRelativePointer (pointer).RelativeMotion += (_, _, x, y, _, _) => moved.Add ((x, y));
            MoveTo (50, 50);
            var locked = false;
            var constraint = _registry.Bind<ZwpPointerConstraintsV1> (_names["zwp_pointer_constraints_v1"], 1)
                .LockPointer (window.Surface!, pointer, null, ZwpPointerConstraintsV1Lifetime.Persistent);
            constraint.Locked += () => locked = true;
            Until (() => locked);

            MoveTo (60, 45);

            Until (() => moved.Contains ((10, -5)));
            Assert.Equal ((50d, 50d), _host.Invoke (() => _host.Compositor.Seat.Position));
        }

        [Fact]
        public void AConfinedPointerCannotLeave ()
        {
            var window = Window ();
            var pointer = _seat.GetPointer ();
            MoveTo (50, 50);
            var confined = false;
            _registry.Bind<ZwpPointerConstraintsV1> (_names["zwp_pointer_constraints_v1"], 1)
                .ConfinePointer (window.Surface!, pointer, null, ZwpPointerConstraintsV1Lifetime.Persistent)
                .Confined += () => confined = true;
            Until (() => confined);

            MoveTo (500, 60);

            // It slides along the edge instead.
            Assert.Equal ((50d, 60d), _host.Invoke (() => _host.Compositor.Seat.Position));
        }

        [Fact]
        public void GesturesReachTheWindowAndThreeFingersSwitchWorkspace ()
        {
            var window = Window ();
            var pointer = _seat.GetPointer ();
            var gestures = _registry.Bind<ZwpPointerGesturesV1> (_names["zwp_pointer_gestures_v1"], 3);
            var heard = new List<string> ();
            var pinch = gestures.GetPinchGesture (pointer);
            pinch.Begin += (_, _, _, fingers) => heard.Add ($"begin {fingers}");
            pinch.Update += (_, _, _, scale, _) => heard.Add ($"scale {scale}");
            pinch.End += (_, _, cancelled) => heard.Add ($"end {cancelled}");
            MoveTo (50, 50);
            Settle ();

            _host.Do (compositor => {
                compositor.Seat.GestureBegin (Seat.Gesture.Pinch, 2);
                compositor.Seat.GestureUpdate (0, 0, 1.5);
                compositor.Seat.GestureEnd (cancelled: false);
            });

            Until (() => heard.Count == 3);
            Assert.Equal (["begin 2", "scale 1.5", "end 0"], heard);

            _host.Do (compositor => {
                compositor.Seat.GestureBegin (Seat.Gesture.Swipe, 3);
                compositor.Seat.GestureUpdate (-200, 10);
                compositor.Seat.GestureEnd (cancelled: false);
            });
            Assert.Equal (1, _host.Invoke (() => _host.Compositor.Workspace));
        }

        [Fact]
        public void AWindowCanHaveTheShortcutsUntilTheyAreTakenBack ()
        {
            var window = Window ();
            var closes = 0;
            window.CloseRequested += () => closes++;
            var active = false;
            var inhibitor = _registry.Bind<ZwpKeyboardShortcutsInhibitManagerV1> (_names["zwp_keyboard_shortcuts_inhibit_manager_v1"], 1)
                .InhibitShortcuts (window.Surface!, _seat);
            inhibitor.Active += () => active = true;
            inhibitor.Inactive += () => active = false;
            Until (() => active);

            void Press (uint code, uint modifiers) => _host.Do (compositor => {
                compositor.Seat.Modifiers (modifiers, 0, 0, 0);
                compositor.Seat.Key (code, true);
                compositor.Seat.Key (code, false);
                compositor.Seat.Modifiers (0, 0, 0, 0);
            });

            Press (Q, Super);
            Settle ();
            Assert.Equal (0, closes);

            Press (Escape, Super | Shift);
            Until (() => !active);
            Press (Q, Super);
            Until (() => closes == 1);
        }

        [Fact]
        public void ProgramsHearWhenNobodyIsThereAndCanSwitchTheScreenOff ()
        {
            var idle = new List<string> ();
            var notification = _registry.Bind<ExtIdleNotifierV1> (_names["ext_idle_notifier_v1"], 2).GetIdleNotification (200, _seat);
            notification.Idled += () => idle.Add ("idled");
            notification.Resumed += () => idle.Add ("resumed");

            Until (() => idle.Count == 1);
            MoveTo (10, 10);
            Until (() => idle.Count >= 2);
            Assert.Equal ("resumed", idle[1]);

            var modes = new List<ZwlrOutputPowerV1Mode> ();
            var output = _registry.Bind<WlOutput> (_names["wl_output"], 4);
            var power = _registry.Bind<ZwlrOutputPowerManagerV1> (_names["zwlr_output_power_manager_v1"], 1).GetOutputPower (output);
            power.Mode += modes.Add;
            power.SetMode (ZwlrOutputPowerV1Mode.Off);
            Until (() => modes.Contains (ZwlrOutputPowerV1Mode.Off));
            Assert.True (_host.Invoke (() => _host.Compositor.IsBlanked));
            MoveTo (20, 20);
            Until (() => modes[^1] == ZwlrOutputPowerV1Mode.On);
        }

        private sealed class Ramps : IGamma
        {
            public int GammaSize => 4;
            public ushort[]? Set;
            public int Resets;

            public bool SetGamma (ReadOnlySpan<ushort> ramps)
            {
                Set = ramps.ToArray ();
                return true;
            }

            public void ResetGamma () => Resets++;
        }

        [Fact]
        public void ANightLightCanBendTheColoursAndTheyAreSetStraightAfter ()
        {
            var screen = new Ramps ();
            _host.Do (compositor => compositor.Gamma = screen);
            var output = _registry.Bind<WlOutput> (_names["wl_output"], 4);
            var control = _registry.Bind<ZwlrGammaControlManagerV1> (_names["zwlr_gamma_control_manager_v1"], 1).GetGammaControl (output);
            uint size = 0;
            control.GammaSize += value => size = value;
            Until (() => size == 4);

            var path = Path.GetTempFileName ();
            File.WriteAllBytes (path, Enumerable.Range (0, 24).Select (i => (byte) i).ToArray ());
            using (var file = File.OpenHandle (path))
                control.SetGamma ((int) file.DangerousGetHandle ());
            Until (() => _host.Invoke (() => screen.Set) is not null);
            File.Delete (path);
            Assert.Equal (12, screen.Set!.Length);
            Assert.Equal (0x0100, screen.Set[0]);

            control.Destroy ();
            Until (() => _host.Invoke (() => screen.Resets) == 1);
        }

        [Fact]
        public void TheDesktopsNightLightMakesWayForAProgramsAndComesBack ()
        {
            var screen = new Ramps ();
            _host.Do (compositor => {
                compositor.Gamma = screen;
                compositor.Warm (3500);
            });
            // Red is left, and blue is taken down the most.
            var warm = _host.Invoke (() => screen.Set)!;
            Assert.Equal (ushort.MaxValue, warm[3]);
            Assert.True (warm[11] < warm[7] && warm[7] < warm[3]);

            var output = _registry.Bind<WlOutput> (_names["wl_output"], 4);
            var control = _registry.Bind<ZwlrGammaControlManagerV1> (_names["zwlr_gamma_control_manager_v1"], 1).GetGammaControl (output);
            uint size = 0;
            control.GammaSize += value => size = value;
            Until (() => size == 4);
            _host.Do (compositor => {
                screen.Set = null;
                compositor.Warm (4000);
            });
            Assert.Null (_host.Invoke (() => screen.Set));

            control.Destroy ();
            Until (() => _host.Invoke (() => screen.Set) is not null);
            _host.Do (compositor => compositor.Warm (0));
            Assert.Equal (2, _host.Invoke (() => screen.Resets));
        }

        [Fact]
        public void AClipboardToolReadsAndSetsTheSelectionWithoutAWindow ()
        {
            var manager = _registry.Bind<ExtDataControlManagerV1> (_names["ext_data_control_manager_v1"], 1);
            var seen = new List<string> ();
            ExtDataControlOfferV1? selection = null;
            var device = manager.GetDataDevice (_seat);
            device.DataOffer += offer => offer.Offer += seen.Add;
            device.Selection += offer => selection = offer;

            var source = manager.CreateDataSource ();
            source.Offer ("text/plain");
            source.Send += (_, fd) => {
                using var stream = new FileStream (new SafeFileHandle (fd, ownsHandle: true), FileAccess.Write);
                stream.Write ("kept"u8);
            };
            device.SetSelection (source);

            Until (() => selection is not null && seen.Contains ("text/plain"));

            using var pipe = new System.IO.Pipes.AnonymousPipeServerStream (System.IO.Pipes.PipeDirection.In);
            selection!.Receive ("text/plain", (int) pipe.ClientSafePipeHandle.DangerousGetHandle ());
            Settle ();
            pipe.DisposeLocalCopyOfClientHandle ();
            var text = Task.Run (() => new StreamReader (pipe).ReadToEnd ());
            Until (() => text.IsCompleted);
            Assert.Equal ("kept", Read (text));
        }

        [Fact]
        public void WhatWasCopiedOutlivesTheProgramThatCopiedItUnlessItIsAPassword ()
        {
            var manager = _registry.Bind<ExtDataControlManagerV1> (_names["ext_data_control_manager_v1"], 1);
            var device = manager.GetDataDevice (_seat);

            ExtDataControlSourceV1 Copy (params string[] types)
            {
                var sent = 0;
                var source = manager.CreateDataSource ();
                foreach (var type in types)
                    source.Offer (type);
                source.Send += (_, fd) => {
                    using var stream = new FileStream (new SafeFileHandle (fd, ownsHandle: true), FileAccess.Write);
                    stream.Write ("kept"u8);
                    sent++;
                };
                device.SetSelection (source);
                // It is asked for at once, with nobody pasting.
                Until (() => sent > 0 || types.Contains ("x-kde-passwordManagerHint") && Settled ());
                Settle ();
                return source;

                bool Settled ()
                {
                    Settle ();
                    return true;
                }
            }

            Offering? Selection () => _host.Invoke (() => _host.Compositor.Clipboard.Selection);

            Copy ("text/plain").Destroy ();
            Settle ();
            Until (() => Selection () is { Types: ["text/plain"] });
            using var pipe = new System.IO.Pipes.AnonymousPipeServerStream (System.IO.Pipes.PipeDirection.In);
            _host.Do (compositor => Offering.Deliver (compositor.Clipboard.Selection, compositor.Clipboard.Selection, "text/plain",
                Duplicate ((int) pipe.ClientSafePipeHandle.DangerousGetHandle ())));
            pipe.DisposeLocalCopyOfClientHandle ();
            var text = Task.Run (() => new StreamReader (pipe).ReadToEnd ());
            Until (() => text.IsCompleted);
            Assert.Equal ("kept", Read (text));

            Copy ("text/plain", "x-kde-passwordManagerHint").Destroy ();
            Settle ();
            Until (() => Selection () is null);
        }

        [DllImport ("libc", EntryPoint = "dup")]
        private static extern int Duplicate (int descriptor);

        private static string Read (Task<string> done) => done.GetAwaiter ().GetResult ();

        [Fact]
        public void AnApplicationHearsWhenItsPictureWasShown ()
        {
            var window = Window ();
            var presentation = _registry.Bind<WpPresentation> (_names["wp_presentation"], 1);
            uint clock = 0;
            presentation.ClockId += value => clock = value;
            // Once the window has done redrawing itself: a picture replaced before it is seen is discarded.
            for (var i = 0; i < 30; i++)
                _system.Loop.RunOnce (10);
            var shown = false;
            var feedback = presentation.Feedback (window.Surface!);
            feedback.Presented += (_, _, _, _, _, _, _) => shown = true;
            window.Surface!.Commit ();

            Until (() => shown);
            Assert.Equal (1u, clock);
        }

        [Fact]
        public void ADialogStaysOverItsParentAndAModalOneTakesItsPlace ()
        {
            var parent = Window (300, 200);
            var dialog = Window (120, 80, parent, modal: true);

            _host.Do (compositor => {
                var (under, over) = (compositor.Toplevels.Single (t => t.Geometry.Width == 300), compositor.Toplevels.Single (t => t.Geometry.Width == 120));
                Assert.Same (under, over.Parent);
                Assert.Equal (under.Bounds.MidX, over.Bounds.MidX);
                compositor.Activate (under);
                Assert.Same (over, compositor.Active);
            });
        }

        [Fact]
        public void AnotherProgramCanPutItsWindowOverAnExportedOne ()
        {
            var parent = Window (300, 200);
            var child = Window (120, 80);
            string? handle = null;
            var exported = _registry.Bind<ZxdgExporterV2> (_names["zxdg_exporter_v2"], 1).ExportToplevel (parent.Surface!);
            exported.HandleEvent += value => handle = value;
            Until (() => handle is not null);

            var imported = _registry.Bind<ZxdgImporterV2> (_names["zxdg_importer_v2"], 1).ImportToplevel (handle!);
            imported.SetParentOf (child.Surface!);

            Until (() => _host.Invoke (() => _host.Compositor.Toplevels.Any (t => t.Parent is not null)));
        }
    }
}
