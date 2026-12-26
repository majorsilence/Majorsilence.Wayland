using System.Security.Cryptography;
using Majorsilence.Wayland.Server.Protocols;

namespace Majorsilence.Compositor
{
    // xdg-activation: an application asking for one of its windows, or one it has started, to come forward.
    internal sealed partial class Compositor
    {
        // Tokens handed out and not yet used; a bound on what clients can make us keep.
        private const int MaxTokens = 64;

        // Each token, and whether it was asked for by someone the person had just pressed something in.
        private readonly List<(string Token, bool Earned)> _tokens = new ();

        private void BindActivation (XdgActivationV1 activation)
        {
            activation.GetActivationToken += request => {
                var earned = false;
                var used = false;
                request.SetSerial += (serial, _) => earned = Seat.IsInput (serial) && Seat.TypedInto (request.Client);
                request.Commit += () => {
                    if (used) {
                        request.PostError ((uint) XdgActivationTokenV1Error.AlreadyUsed, "The token has already been committed.");
                        return;
                    }

                    used = true;
                    var token = Convert.ToHexString (RandomNumberGenerator.GetBytes (16));
                    if (_tokens.Count == MaxTokens)
                        _tokens.RemoveAt (0);
                    _tokens.Add ((token, earned));
                    request.Done (token);
                };
            };
            activation.Activate += (token, surface) => {
                var at = _tokens.FindIndex (t => t.Token == token);
                var earned = at >= 0 && _tokens[at].Earned;
                if (at >= 0)
                    _tokens.RemoveAt (at);
                if (Find (surface)?.Root.Role is ShellSurface { Window: Toplevel window } && AllToplevels.Contains (window))
                    Request (window, earned);
            };
        }

        // Without the person's say-so a window does not jump in front of what they are doing; it is only
        // marked, on its title bar and on the panel.
        private void Request (Toplevel window, bool earned)
        {
            var active = Toplevels.Count > 0 && Toplevels[^1] == window;
            if (active)
                return;

            if (earned && !IsLocked) {
                window.Urgent = false;
                SwitchWorkspace (Array.FindIndex (_workspaces, w => w.Contains (window)));
                DismissGrab ();
                Activate (window);
            } else {
                window.Urgent = true;
                ScheduleFrame ();
            }
        }
    }
}
