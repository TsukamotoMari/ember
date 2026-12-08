using System.Buffers.Binary;
using System.IO;
using System.Text;
using System.Text.Json;
using Ember.Services.Import;

namespace Ember.Tests;

public class SessionReaderTests
{
    // ----- SNSS builder: mirrors Chromium's on-disk command log -----

    private sealed class Snss
    {
        private readonly MemoryStream _out = new();

        public Snss(int version = 3)
        {
            _out.Write("SNSS"u8);
            Int(_out, version);
        }

        private static void Int(Stream s, int v)
        {
            Span<byte> b = stackalloc byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(b, v);
            s.Write(b);
        }

        public Snss Command(byte id, params int[] ints)
        {
            var payload = new MemoryStream();
            foreach (var i in ints) Int(payload, i);
            return Raw(id, payload.ToArray());
        }

        public Snss Navigation(int tab, int index, string url, string title)
        {
            var body = new MemoryStream();
            Int(body, tab);
            Int(body, index);
            var u = Encoding.UTF8.GetBytes(url);
            Int(body, u.Length);
            body.Write(u);
            body.Write(new byte[(4 - u.Length % 4) % 4]);
            Int(body, title.Length);
            body.Write(Encoding.Unicode.GetBytes(title));
            var pickle = new MemoryStream();
            Int(pickle, (int)body.Length); // pickle header: payload size
            body.WriteTo(pickle);
            return Raw(6, pickle.ToArray());
        }

        private Snss Raw(byte id, byte[] payload)
        {
            Span<byte> size = stackalloc byte[2];
            BinaryPrimitives.WriteUInt16LittleEndian(size, (ushort)(payload.Length + 1));
            _out.Write(size);
            _out.WriteByte(id);
            _out.Write(payload);
            return this;
        }

        public byte[] Bytes => _out.ToArray();
    }

    [Fact]
    public void Snss_replay_yields_open_tabs_in_order_with_selected_navigation()
    {
        var data = new Snss()
            .Command(0, 1, 10).Command(2, 10, 1)       // tab 10 in window 1 at index 1
            .Command(0, 1, 11).Command(2, 11, 0)       // tab 11 at index 0
            .Command(0, 1, 12).Command(2, 12, 2)       // tab 12, closed below
            .Command(0, 2, 20)                         // tab 20 in window 2, window closed below
            .Navigation(10, 0, "https://old.test/", "Old")
            .Navigation(10, 1, "https://ten.test/", "Ten")
            .Command(7, 10, 1)                         // tab 10 shows navigation 1
            .Navigation(11, 0, "https://eleven.test/", "Élf ☃")
            .Navigation(12, 0, "https://closed.test/", "Closed")
            .Command(16, 12, 0)
            .Navigation(20, 0, "https://gone.test/", "Gone")
            .Command(17, 2, 0)
            .Bytes;

        var tabs = SessionReaders.ParseSnss(data)!;

        Assert.Equal(["https://eleven.test/", "https://ten.test/"], tabs.Select(t => t.Url));
        Assert.Equal("Élf ☃", tabs[0].Title);
    }

    [Fact]
    public void Snss_truncated_tail_keeps_complete_records()
    {
        var full = new Snss().Command(0, 1, 1).Navigation(1, 0, "https://a.test/", "A").Bytes;
        var truncated = full.Concat(new byte[] { 0x40, 0x00, 6, 1, 2 }).ToArray(); // claims 64 bytes, has 3
        Assert.Single(SessionReaders.ParseSnss(truncated)!);
    }

    [Theory]
    [InlineData(2)] // encrypted
    [InlineData(4)]
    public void Snss_encrypted_or_unknown_versions_are_refused(int version) =>
        Assert.Null(SessionReaders.ParseSnss(new Snss(version).Bytes));

    [Fact]
    public void Snss_rejects_non_snss_data() => Assert.Null(SessionReaders.ParseSnss("hello world"u8.ToArray()));

    // ----- LZ4 / Firefox -----

    [Fact]
    public void Lz4_decodes_overlapping_back_reference()
    {
        // literals "abc", then a match at offset 3 of length 9 -> "abcabcabcabc", then literal "!"
        byte[] block = [0x35, (byte)'a', (byte)'b', (byte)'c', 3, 0, 0x10, (byte)'!'];
        Assert.Equal("abcabcabcabc!", Encoding.ASCII.GetString(SessionReaders.Lz4BlockDecode(block, 13)));
    }

    [Fact]
    public void Lz4_rejects_offsets_before_start()
    {
        byte[] block = [0x10, (byte)'a', 9, 0];
        Assert.Throws<InvalidDataException>(() => SessionReaders.Lz4BlockDecode(block, 20));
    }

    [Fact]
    public void MozLz4_requires_magic_and_sane_size()
    {
        Assert.Throws<InvalidDataException>(() => SessionReaders.MozLz4Decode("notmozlz4data"u8.ToArray()));
        var huge = "mozLz40\0"u8.ToArray().Concat(BitConverter.GetBytes(int.MaxValue)).ToArray();
        Assert.Throws<InvalidDataException>(() => SessionReaders.MozLz4Decode(huge));
    }

    [Fact]
    public void Firefox_session_uses_one_based_index_and_skips_empty_tabs()
    {
        using var doc = JsonDocument.Parse("""
            {"windows":[{"tabs":[
              {"entries":[{"url":"https://back.test/","title":"Back"},{"url":"https://now.test/","title":"Now"}],"index":2},
              {"entries":[]},
              {"entries":[{"url":"https://noindex.test/","title":"No index"}]}
            ]}]}
            """);
        var tabs = SessionReaders.ParseFirefoxSession(doc.RootElement);
        Assert.Equal(["https://now.test/", "https://noindex.test/"], tabs.Select(t => t.Url));
    }
}
