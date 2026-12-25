using Xunit;

namespace Majorsilence.Shell.Tests
{
    // PAM with rules of the test's own, so that no account and no password of anyone's is tried.
    [System.Runtime.Versioning.SupportedOSPlatform ("linux")]
    public sealed class PamTests : IDisposable
    {
        private readonly DirectoryInfo _rules = Directory.CreateTempSubdirectory ("wl-pam");

        public PamTests ()
        {
            var script = Path.Combine (_rules.FullName, "check.sh");
            // pam_exec hands the password over with a NUL after it.
            File.WriteAllText (script, "#!/bin/sh\n[ \"$(tr -d '\\0')\" = 'open sesame é' ]\n");
            File.SetUnixFileMode (script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            File.WriteAllText (Path.Combine (_rules.FullName, "lock-test"), $"auth required pam_exec.so expose_authtok quiet {script}\n");
        }

        public void Dispose () => _rules.Delete (recursive: true);

        private bool Check (string password, string service = "lock-test")
            => Pam.Check (service, Environment.UserName, password, _rules.FullName);

        [Fact]
        public void TheRightPasswordIsAcceptedAndNoOther ()
        {
            Assert.True (Check ("open sesame é"));
            Assert.False (Check ("open sesame e"));
            Assert.False (Check (string.Empty));
        }

        [Fact]
        public void RulesThatAreMissingLetNobodyIn () => Assert.False (Check ("open sesame é", "no-such-service"));
    }
}
