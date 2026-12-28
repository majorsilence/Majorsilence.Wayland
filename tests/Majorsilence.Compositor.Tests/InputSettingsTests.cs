using System.Text;
using Xunit;

namespace Majorsilence.Compositor.Tests
{
    public sealed class InputSettingsTests
    {
        private static readonly string[] German = ["# KEYBOARD", "XKBMODEL=\"pc105\"", "XKBLAYOUT=\"de\"", "XKBVARIANT=\"nodeadkeys\"", "XKBOPTIONS=\"\""];

        [Fact]
        public void TheSystemsKeyboardIsReadFromWhereTheDistributionKeepsIt ()
        {
            var folder = Directory.CreateTempSubdirectory ("wl-keyboard");
            try {
                var (debian, others) = (Path.Combine (folder.FullName, "keyboard"), Path.Combine (folder.FullName, "vconsole.conf"));
                Assert.Empty (InputSettings.SystemLines (debian, others));
                File.WriteAllLines (others, ["KEYMAP=de", "XKBLAYOUT=de"]);
                Assert.Equal ("de", new InputSettings ().Names (InputSettings.SystemLines (debian, others), _ => null).Layout);
                File.WriteAllLines (debian, ["XKBLAYOUT=\"gb\""]);
                Assert.Equal ("gb", new InputSettings ().Names (InputSettings.SystemLines (debian, others), _ => null).Layout);
            } finally {
                folder.Delete (recursive: true);
            }
        }

        [Fact]
        public void TheSystemsKeyboardIsUsedUnlessAnotherIsAskedFor ()
        {
            Assert.Equal (("pc105", "de", "nodeadkeys", null), new InputSettings ().Names (German, _ => null));
            // Without taking the German variant along.
            Assert.Equal (("pc105", "fr", "", null), new InputSettings (Layout: "fr").Names (German, _ => null));
        }

        [Fact]
        public void TheEnvironmentIsAskedBeforeTheSystem ()
            => Assert.Null (new InputSettings ().Names (German, name => name == "XKB_DEFAULT_LAYOUT" ? "gb" : null).Layout);

        [Fact]
        public void SeveralLayoutsAreGivenAWayBetweenThem ()
        {
            Assert.Equal ("grp:win_space_toggle", new InputSettings (Layout: "us,de").Names ([], _ => null).Options);
            Assert.Equal ("grp:alt_shift_toggle", new InputSettings (Layout: "us,de", Options: "grp:alt_shift_toggle").Names ([], _ => null).Options);
        }

        [Fact]
        public void TheKeymapIsMadeForTheLayoutAsked ()
        {
            var keymap = Encoding.UTF8.GetString (DefaultKeymap.Load ((null, "de", "", null)));

            Assert.Contains ("German", keymap);
        }

        [Fact]
        public void ALayoutThatDoesNotExistStillGivesAKeyboard ()
            => Assert.NotEmpty (DefaultKeymap.Load ((null, "no-such-layout", null, null)));
    }
}
