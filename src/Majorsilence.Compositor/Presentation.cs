using System.Diagnostics;
using Majorsilence.Wayland.Server.Protocols;

namespace Majorsilence.Compositor
{
    // Telling applications when what they drew reached the screen (presentation-time), so that video can be
    // kept in step with its sound.
    internal sealed partial class Compositor
    {
        // Sent to the screen, and waiting to hear that it is on it.
        private readonly List<WpPresentationFeedback> _inFlight = new ();
        private uint _framesShown;

        /// <summary>
        /// True if whoever shows the picture says when it was shown, with <see cref="FrameSent"/> and
        /// <see cref="FrameShown"/>. Otherwise it counts as shown once drawn.
        /// </summary>
        public bool ReportsFrames { get; set; }

        private void BindPresentation (WpPresentation presentation)
        {
            presentation.Feedback += (surface, feedback) => Find (surface)?.Feedback (feedback);
            // Times are by CLOCK_MONOTONIC, as the kernel's for a page flip are.
            const uint monotonic = 1;
            presentation.ClockId (monotonic);
        }

        /// <summary>The picture as it now stands is on its way to the screen.</summary>
        public void FrameSent ()
        {
            foreach (var surface in _surfaces)
                if (!IsHidden (surface))
                    surface.TakeFeedback (_inFlight);
        }

        /// <summary>What was last sent is on the screen.</summary>
        /// <param name="seconds">When, by the monotonic clock.</param>
        /// <param name="nanoseconds">The rest of that.</param>
        /// <param name="sequence">The screen's own count of its frames.</param>
        /// <param name="flags">How the time is known.</param>
        public void FrameShown (ulong seconds, uint nanoseconds, ulong sequence, WpPresentationFeedbackKind flags)
        {
            if (_inFlight.Count == 0)
                return;

            var refresh = (uint) (1_000_000_000 / Math.Max (1, PrimaryOutput.Refresh));
            foreach (var feedback in _inFlight) {
                if (feedback.IsDestroyed || feedback.Client.IsDisconnected)
                    continue;

                foreach (var output in PrimaryOutput.ResourcesOf (feedback.Client))
                    feedback.SyncOutput (output);
                feedback.Presented ((uint) (seconds >> 32), (uint) seconds, nanoseconds, refresh,
                    (uint) (sequence >> 32), (uint) sequence, flags);
            }

            _inFlight.Clear ();
            Server.Flush ();
        }

        // Without a screen that reports, it is shown as soon as it is drawn.
        private void ShownAtOnce ()
        {
            if (ReportsFrames)
                return;

            FrameSent ();
            var now = Stopwatch.GetTimestamp ();
            FrameShown ((ulong) (now / Stopwatch.Frequency), (uint) (now % Stopwatch.Frequency * 1_000_000_000 / Stopwatch.Frequency),
                ++_framesShown, default);
        }
    }
}
