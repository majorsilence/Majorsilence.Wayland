using Majorsilence.Forms;
using Majorsilence.Forms.Backends;

namespace Majorsilence.Shell
{
    /// <summary>Puts one of polkit's questions to the person, and their answer to the helper.</summary>
    internal static class Authorizer
    {
        private const int Attempts = 3;

        /// <summary>
        /// Asks for the password, a few times if need be. Call on the desktop's thread; the answer is true once
        /// the helper has been satisfied, false if the person gave up or could not.
        /// </summary>
        /// <param name="show">Puts the prompt on the screen.</param>
        /// <param name="connect">Reaches a new helper, one for each attempt.</param>
        public static Task<bool> RunAsync (Authorization asked, Action<PasswordPrompt> show,
            Func<CancellationToken, Task<Stream>> connect, CancellationToken cancel)
        {
            var desktop = Platform.Backend;
            var prompt = new PasswordPrompt (asked);
            var closed = CancellationTokenSource.CreateLinkedTokenSource (cancel);
            prompt.FormClosed += (_, _) => closed.Cancel ();
            show (prompt);

            // The helper is spoken to away from the screen's thread, which everything seen goes back to.
            Task<T> On<T> (Func<T> action)
            {
                var done = new TaskCompletionSource<T> (TaskCreationOptions.RunContinuationsAsynchronously);
                desktop.Post (() => done.SetResult (action ()));
                return done.Task;
            }

            return Task.Run (async () => {
                try {
                    for (var attempt = 0; attempt < Attempts; attempt++) {
                        await using var helper = await connect (closed.Token);
                        if (await PolkitHelper.AuthenticateAsync (helper, asked.User, asked.Cookie,
                                async (question, echo) => await (await On (() => prompt.AskAsync (question, echo))).WaitAsync (closed.Token),
                                said => desktop.Post (() => prompt.Tell (said)),
                                closed.Token))
                            return true;

                        desktop.Post (() => prompt.Tell ("That is not it. Try again"));
                    }

                    return false;
                } finally {
                    desktop.Post (() => {
                        prompt.Close ();
                        prompt.Dispose ();
                        closed.Dispose ();
                    });
                }
            });
        }
    }
}
