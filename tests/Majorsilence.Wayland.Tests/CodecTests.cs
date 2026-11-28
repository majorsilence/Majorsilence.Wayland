using Xunit;

namespace Majorsilence.Wayland.Tests
{
    public class CodecTests
    {
        [Fact]
        public void Writer_produces_the_wire_format ()
        {
            var bytes = new WaylandMessageWriter ().Begin (3, 2).UInt (7).Int (-1).String ("wl_shm").Complete ();

            Assert.Equal (new byte[] {
                3, 0, 0, 0,             // object id
                2, 0, 28, 0,            // opcode, size
                7, 0, 0, 0,
                0xff, 0xff, 0xff, 0xff,
                7, 0, 0, 0,             // string length includes the NUL
                (byte) 'w', (byte) 'l', (byte) '_', (byte) 's', (byte) 'h', (byte) 'm', 0, 0
            }, bytes.ToArray ());
        }

        [Fact]
        public void Reused_writer_zeroes_string_padding ()
        {
            var writer = new WaylandMessageWriter ();
            writer.Begin (1, 0).UInt (uint.MaxValue).UInt (uint.MaxValue).Complete ();

            var bytes = writer.Begin (1, 0).String ("a").Complete ();

            Assert.Equal (new byte[] { (byte) 'a', 0, 0, 0 }, bytes.Slice (12).ToArray ());
        }

        [Fact]
        public void Reader_reads_back_what_the_writer_wrote ()
        {
            var bytes = new WaylandMessageWriter ().Begin (1, 0).String ("héllo").Int (-5).Complete ();

            var reader = new WaylandMessageReader (bytes.Slice (8));

            Assert.Equal ("héllo", reader.String ());
            Assert.Equal (-5, reader.Int ());
        }

        [Theory]
        [InlineData (new byte[] { 1, 0 })]                                      // truncated integer
        [InlineData (new byte[] { 0xff, 0xff, 0xff, 0xff })]                    // absurd string length
        [InlineData (new byte[] { 4, 0, 0, 0, 1, 2, 3, 4 })]                    // no NUL terminator
        [InlineData (new byte[] { 5, 0, 0, 0, 1, 2, 3, 4, 0 })]                 // padding missing
        public void Reader_rejects_malformed_strings (byte[] body)
        {
            Assert.Throws<WaylandProtocolException> (() => new WaylandMessageReader (body).String ());
        }
    }
}
