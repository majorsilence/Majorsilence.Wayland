using System.Diagnostics;
using Majorsilence.Wayland.Server;
using Majorsilence.Wayland.Server.Protocols;

namespace Majorsilence.Compositor
{
    // Telling other programs when nobody has touched anything for a while (ext-idle-notify), and letting
    // them switch the screen off and on (wlr-output-power-management).
    internal sealed partial class Compositor
    {
        private readonly List<IdleWatch> _watches = new ();
        private readonly List<ZwlrOutputPowerV1> _powers = new ();

        private void CreateIdleGlobals ()
        {
            Server.CreateGlobal<ExtIdleNotifierV1> (2, notifier => {
                notifier.GetIdleNotification += (notification, timeout, _) => Watch (notification, timeout, inhibited: true);
                notifier.GetInputIdleNotification += (notification, timeout, _) => Watch (notification, timeout, inhibited: false);
            });
            Server.CreateGlobal<ZwlrOutputPowerManagerV1> (1, manager => manager.GetOutputPower += (power, _) => {
                _powers.Add (power);
                power.Destroyed += () => _powers.Remove (power);
                power.SetMode += mode => {
                    if (mode is not (ZwlrOutputPowerV1Mode.Off or ZwlrOutputPowerV1Mode.On)) {
                        power.PostError ((uint) ZwlrOutputPowerV1Error.InvalidMode, "There is no such mode.");
                        return;
                    }

                    // Off is darkness like any other: whoever touches something lights it again.
                    var off = mode == ZwlrOutputPowerV1Mode.Off;
                    if (off != IsBlanked) {
                        if (off)
                            Blank (true);
                        else
                            Activity ();
                        Server.Flush ();
                    }
                };
                SendPower (power);
            });
        }

        private void SendPower (ZwlrOutputPowerV1 power) => power.Mode (IsBlanked ? ZwlrOutputPowerV1Mode.Off : ZwlrOutputPowerV1Mode.On);

        private void Watch (ExtIdleNotificationV1 notification, uint timeout, bool inhibited)
        {
            var watch = new IdleWatch (notification, TimeSpan.FromMilliseconds (timeout), inhibited) { Since = Stopwatch.GetTimestamp () };
            watch.Timer = Server.CreateTimer (() => Check (watch));
            _watches.Add (watch);
            notification.Destroyed += () => {
                _watches.Remove (watch);
                watch.Timer.Stop ();
            };
            Start (watch, watch.Timeout);
        }

        private static void Start (IdleWatch watch, TimeSpan after)
            => watch.Timer!.Start (after > TimeSpan.FromMilliseconds (1) ? after : TimeSpan.FromMilliseconds (1));

        // The timer is not set afresh at every movement of the mouse: when it goes off, it looks how long it has
        // really been.
        private void Check (IdleWatch watch)
        {
            if (watch.Inhibited && _inhibitors.Any (s => !IsLocked && s.IsOnOutput))
                watch.Since = Stopwatch.GetTimestamp ();

            var idle = Stopwatch.GetElapsedTime (Math.Max (watch.Since, _active));
            if (idle < watch.Timeout) {
                Start (watch, watch.Timeout - idle);
                return;
            }

            watch.Idle = true;
            watch.Notification.Idled ();
            Server.Flush ();
        }

        // Somebody is there again.
        private void Resume ()
        {
            foreach (var watch in _watches.Where (w => w.Idle)) {
                watch.Idle = false;
                watch.Notification.Resumed ();
                Start (watch, watch.Timeout);
            }
        }

        private sealed class IdleWatch (ExtIdleNotificationV1 notification, TimeSpan timeout, bool inhibited)
        {
            public ExtIdleNotificationV1 Notification { get; } = notification;
            public TimeSpan Timeout { get; } = timeout;
            public bool Inhibited { get; } = inhibited;
            public WaylandTimer? Timer { get; set; }
            public long Since { get; set; }
            public bool Idle { get; set; }
        }
    }
}
