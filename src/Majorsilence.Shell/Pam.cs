using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace Majorsilence.Shell
{
    /// <summary>Checks a password the way logging in does, through PAM.</summary>
    internal static unsafe partial class Pam
    {
        private const string Library = "libpam.so.0";
        private const int Success = 0, ConversationError = 19;
        private const int PromptEchoOff = 1, PromptEchoOn = 2;

        /// <summary>False if PAM is not there to ask, in which case the screen had better not be locked.</summary>
        public static bool IsAvailable => NativeLibrary.TryLoad (Library, out _);

        /// <summary>The system's own rules for the lock screen if it has some, else those for logging in.</summary>
        public static string DefaultService => File.Exists ("/etc/pam.d/majorsilence-lock") ? "majorsilence-lock" : "login";

        /// <summary>
        /// Whether <paramref name="password"/> is <paramref name="user"/>'s. Slow when it is not, on purpose;
        /// anything going wrong counts as no.
        /// </summary>
        /// <param name="directory">Where to find the rules, if not where the system keeps them.</param>
        public static bool Check (string service, string user, string password, string? directory = null)
        {
            var bytes = new byte[Encoding.UTF8.GetByteCount (password) + 1];
            Encoding.UTF8.GetBytes (password, bytes);
            try {
                fixed (byte* secret = bytes) {
                    var conversation = new Conversation { Function = &Answer, Data = (nint) secret };
                    nint handle;
                    var status = directory is null
                        ? pam_start (service, user, &conversation, &handle)
                        : pam_start_confdir (service, user, &conversation, directory, &handle);
                    if (status != Success)
                        return false;

                    status = pam_authenticate (handle, 0);
                    _ = pam_end (handle, status);
                    return status == Success;
                }
            } finally {
                Array.Clear (bytes);
            }
        }

        // PAM asks; every question that wants typing is answered with the password. It frees what it is given.
        [UnmanagedCallersOnly (CallConvs = [typeof (CallConvCdecl)])]
        private static int Answer (int count, Message** messages, Response** responses, nint data)
        {
            if (count <= 0 || count > 32)
                return ConversationError;

            var answers = (Response*) calloc ((nuint) count, (nuint) sizeof (Response));
            if (answers is null)
                return ConversationError;

            for (var i = 0; i < count; i++)
                if (messages[i]->Style is PromptEchoOff or PromptEchoOn)
                    answers[i].Text = strdup (data);
            *responses = answers;
            return Success;
        }

        [StructLayout (LayoutKind.Sequential)]
        private struct Conversation
        {
            public delegate* unmanaged[Cdecl]<int, Message**, Response**, nint, int> Function;
            public nint Data;
        }

        [StructLayout (LayoutKind.Sequential)]
        private struct Message
        {
            public int Style;
            public nint Text;
        }

        [StructLayout (LayoutKind.Sequential)]
        private struct Response
        {
            public nint Text;
            public int Code;
        }

        [LibraryImport (Library, StringMarshalling = StringMarshalling.Utf8)]
        private static partial int pam_start (string service, string user, Conversation* conversation, nint* handle);

        [LibraryImport (Library, StringMarshalling = StringMarshalling.Utf8)]
        private static partial int pam_start_confdir (string service, string user, Conversation* conversation, string directory, nint* handle);

        [LibraryImport (Library)]
        private static partial int pam_authenticate (nint handle, int flags);

        [LibraryImport (Library)]
        private static partial int pam_end (nint handle, int status);

        [LibraryImport ("libc.so.6")]
        private static partial nint calloc (nuint count, nuint size);

        [LibraryImport ("libc.so.6")]
        private static partial nint strdup (nint text);
    }
}
