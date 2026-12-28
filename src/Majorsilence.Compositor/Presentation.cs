using System.Diagnostics;
using Majorsilence.Wayland.Server.Protocols;

namespace Majorsilence.Compositor
{
    // Telling applications when what they drew reached the screen (presentation-time), so that video can be
    // kept in step with its sound.
    internal sealed partial class Compositor
    {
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

        /// <summary>The picture as it now stands is on its way to a screen.</summary>
        public void FrameSent (Output output)
        {
            // What is on several goes by the first of them.
            foreach (var surface in _surfaces)
                if (!IsHidden (surface) && (surface.Outputs.Count > 0 ? surface.Outputs[0] : PrimaryOutput) == output)
                    surface.TakeFeedback (output.InFlight);
        }

        /// <summary>What was last sent is on the screen.</summary>
        /// <param name="output">Which screen.</param>
        /// <param name="seconds">When, by the monotonic clock.</param>
        /// <param name="nanoseconds">The rest of that.</param>
        /// <param name="sequence">The screen's own count of its frames.</param>
        /// <param name="flags">How the time is known.</param>
        public void FrameShown (Output output, ulong seconds, uint nanoseconds, ulong sequence, WpPresentationFeedbackKind flags)
        {
            if (output.InFlight.Count == 0)
                return;

            var refresh = (uint) (1_000_000_000 / Math.Max (1, output.Refresh));
            foreach (var feedback in output.InFlight) {
                if (feedback.IsDestroyed || feedback.Client.IsDisconnected)
                    continue;

                foreach (var resource in output.ResourcesOf (feedback.Client))
                    feedback.SyncOutput (resource);
                feedback.Presented ((uint) (seconds >> 32), (uint) seconds, nanoseconds, refresh,
                    (uint) (sequence >> 32), (uint) sequence, flags);
            }

            output.InFlight.Clear ();
            Server.Flush ();
        }

        // Without a screen that reports, it is shown as soon as it is drawn.
        private void ShownAtOnce ()
        {
            if (ReportsFrames)
                return;

            var now = Stopwatch.GetTimestamp ();
            _framesShown++;
            foreach (var output in _outputs) {
                FrameSent (output);
                FrameShown (output, (ulong) (now / Stopwatch.Frequency), (uint) (now % Stopwatch.Frequency * 1_000_000_000 / Stopwatch.Frequency),
                    _framesShown, default);
            }
        }
    }
}
