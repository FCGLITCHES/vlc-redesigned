using System.Buffers.Binary;
using System.IO;
using System.Text;

namespace VlcRedesign.Platform;

/// <summary>
/// The tags and cover picture of a music file, read from the file itself: ID3 (mp3, and where wav or aiff carry it),
/// FLAC, Ogg Vorbis and Opus, and MP4 (m4a, and film files with tags).
/// </summary>
internal sealed class Tags
{
    private const int MaxTag = 32 << 20;
    public Dictionary<string, string> Text { get; } = new(StringComparer.OrdinalIgnoreCase);
    public byte[]? Cover { get; private set; }

    public string Get(string name) => Text.GetValueOrDefault(name, "");

    public static Tags Read(string path)
    {
        var t = new Tags();
        try
        {
            using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
            var head = new byte[12];
            if (f.ReadAtLeast(head, 12, false) < 12) return t;
            f.Position = 0;
            if (Is(head, 0, "ID3")) t.Id3(f);
            else if (Is(head, 0, "fLaC")) t.Flac(f);
            else if (Is(head, 0, "OggS")) t.Ogg(f);
            else if (Is(head, 4, "ftyp")) t.Mp4(f, f.Length, "");
            else if (Is(head, 0, "RIFF") || Is(head, 0, "FORM")) t.Chunks(f, head[0] == 'F');
            if (t.Text.Count == 0 && path.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase)) t.Id3v1(f);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or IndexOutOfRangeException or OverflowException or FormatException) { }
        return t;
    }

    private static bool Is(ReadOnlySpan<byte> b, int at, string what)
    {
        if (b.Length < at + what.Length) return false;
        for (int i = 0; i < what.Length; i++) if (b[at + i] != what[i]) return false;
        return true;
    }

    private void Set(string name, string? value)
    {
        value = value?.Trim('\0', ' ', '\uFEFF');
        if (string.IsNullOrEmpty(value)) return;
        Text[name] = Text.TryGetValue(name, out var before) && before != value && name is "artist" or "genre" && before.Length > 0 ? before + ", " + value : value;
    }

    private void Picture(byte[] data, bool front)
    {
        if (data.Length > 16 && (Cover == null || front)) Cover = data;
    }

    // ---------------------------------------------------------------- ID3

    private static int Synchsafe(ReadOnlySpan<byte> b) => (b[0] & 0x7F) << 21 | (b[1] & 0x7F) << 14 | (b[2] & 0x7F) << 7 | b[3] & 0x7F;

    private void Id3(Stream f)
    {
        var h = new byte[10];
        f.ReadExactly(h);
        int version = h[3], size = Synchsafe(h.AsSpan(6));
        if (version is < 2 or > 4 || size <= 0 || size > MaxTag) return;
        var b = new byte[Math.Min(size, f.Length - f.Position)];
        f.ReadExactly(b);
        if ((h[5] & 0x80) != 0 && version < 4) b = Unsync(b);
        int at = 0;
        if ((h[5] & 0x40) != 0 && version > 2) at = version == 4 ? Synchsafe(b) : 4 + BinaryPrimitives.ReadInt32BigEndian(b);
        int idLength = version == 2 ? 3 : 4, header = version == 2 ? 6 : 10;
        while (at >= 0 && at + header < b.Length && b[at] != 0)
        {
            string id = Encoding.ASCII.GetString(b, at, idLength);
            int n = version switch
            {
                2 => b[at + 3] << 16 | b[at + 4] << 8 | b[at + 5],
                3 => BinaryPrimitives.ReadInt32BigEndian(b.AsSpan(at + 4)),
                _ => Synchsafe(b.AsSpan(at + 4)),
            };
            int flags = version == 2 ? 0 : b[at + 9];
            at += header;
            if (n <= 0 || at + n > b.Length) break;
            var body = b.AsSpan(at, n).ToArray();
            at += n;
            if (version == 4 && (flags & 0x01) != 0 && body.Length > 4) body = body[4..];
            if (version == 4 && (flags & 0x02) != 0) body = Unsync(body);
            Frame(id, body);
        }
    }

    private static byte[] Unsync(byte[] b)
    {
        var o = new List<byte>(b.Length);
        for (int i = 0; i < b.Length; i++) { o.Add(b[i]); if (b[i] == 0xFF && i + 1 < b.Length && b[i + 1] == 0) i++; }
        return [.. o];
    }

    private static Encoding Of(byte code) => code switch { 1 => Encoding.Unicode, 2 => Encoding.BigEndianUnicode, 3 => Encoding.UTF8, _ => Encoding.Latin1 };

    private static string Decode(byte code, ReadOnlySpan<byte> b)
    {
        if (code == 1 && b.Length >= 2 && b[0] == 0xFE && b[1] == 0xFF) return Encoding.BigEndianUnicode.GetString(b[2..]);
        return Of(code).GetString(b);
    }

    /// <summary>The end of a text that stops at a zero, and where the next thing starts.</summary>
    private static (int End, int Next) Zero(byte[] b, int from, byte code)
    {
        if (code is 1 or 2)
        {
            for (int i = from; i + 1 < b.Length; i += 2) if (b[i] == 0 && b[i + 1] == 0) return (i, i + 2);
            return (b.Length, b.Length);
        }
        int z = Array.IndexOf(b, (byte)0, from);
        return z < 0 ? (b.Length, b.Length) : (z, z + 1);
    }

    private void Frame(string id, byte[] b)
    {
        string? name = id switch
        {
            "TIT2" or "TT2" => "title", "TPE1" or "TP1" => "artist", "TPE2" or "TP2" => "albumartist", "TALB" or "TAL" => "album",
            "TCON" or "TCO" => "genre", "TRCK" or "TRK" => "track", "TPOS" or "TPA" => "disc", "TYER" or "TYE" or "TDRC" => "year", _ => null,
        };
        if (name != null && b.Length > 1)
        {
            var text = Decode(b[0], b.AsSpan(1)).Trim('\0');
            foreach (var one in text.Split('\0', StringSplitOptions.RemoveEmptyEntries)) Set(name, name == "genre" ? Genre(one) : name == "year" && one.Length > 4 ? one[..4] : one);
        }
        else if (id is "COMM" or "COM" && b.Length > 5)
        {
            var (_, next) = Zero(b, 4, b[0]);
            if (next < b.Length && !Text.ContainsKey("comment")) Set("comment", Decode(b[0], b.AsSpan(next)));
        }
        else if (id is "APIC" or "PIC" && b.Length > 12)
        {
            int at = id == "PIC" ? 4 : Zero(b, 1, 0).Next;
            byte kind = b[at];
            Picture(b[Zero(b, at + 1, b[0]).Next..], kind == 3);
        }
    }

    // "(17)", "17" and "(17)Rock" name a genre by its number in the old list.
    private static string Genre(string text)
    {
        string t = text.Trim(), digits = t.StartsWith('(') && t.IndexOf(')') is > 0 and var close ? t[1..close] : t;
        if (t.StartsWith('(') && t.IndexOf(')') + 1 < t.Length && t.Contains(')')) return t[(t.IndexOf(')') + 1)..];
        return int.TryParse(digits, out var n) && n >= 0 && n < Genres.Length ? Genres[n] : t;
    }

    private static readonly string[] Genres = ("Blues,Classic Rock,Country,Dance,Disco,Funk,Grunge,Hip-Hop,Jazz,Metal,New Age,Oldies,Other,Pop,R&B,Rap,Reggae,Rock,Techno,"
        + "Industrial,Alternative,Ska,Death Metal,Pranks,Soundtrack,Euro-Techno,Ambient,Trip-Hop,Vocal,Jazz+Funk,Fusion,Trance,Classical,Instrumental,Acid,House,"
        + "Game,Sound Clip,Gospel,Noise,Alternative Rock,Bass,Soul,Punk,Space,Meditative,Instrumental Pop,Instrumental Rock,Ethnic,Gothic,Darkwave,Techno-Industrial,"
        + "Electronic,Pop-Folk,Eurodance,Dream,Southern Rock,Comedy,Cult,Gangsta,Top 40,Christian Rap,Pop/Funk,Jungle,Native American,Cabaret,New Wave,Psychedelic,"
        + "Rave,Showtunes,Trailer,Lo-Fi,Tribal,Acid Punk,Acid Jazz,Polka,Retro,Musical,Rock & Roll,Hard Rock").Split(',');

    private void Id3v1(Stream f)
    {
        if (f.Length < 128) return;
        f.Position = f.Length - 128;
        var b = new byte[128];
        f.ReadExactly(b);
        if (!Is(b, 0, "TAG")) return;
        string S(int at, int n) => Encoding.Latin1.GetString(b, at, n).Split('\0')[0];
        Set("title", S(3, 30));
        Set("artist", S(33, 30));
        Set("album", S(63, 30));
        Set("year", S(93, 4));
        if (b[125] == 0 && b[126] != 0) Set("track", b[126].ToString());
        if (b[127] < Genres.Length) Set("genre", Genres[b[127]]);
    }

    // wav and aiff: a chunk named id3, or wav's own INFO list.
    private void Chunks(Stream f, bool big)
    {
        f.Position = 12;
        var h = new byte[8];
        while (f.Position + 8 < f.Length)
        {
            f.ReadExactly(h);
            uint n = big ? BinaryPrimitives.ReadUInt32BigEndian(h.AsSpan(4)) : BinaryPrimitives.ReadUInt32LittleEndian(h.AsSpan(4));
            long next = f.Position + n + (n & 1);
            string id = Encoding.ASCII.GetString(h, 0, 4);
            if (id is "id3 " or "ID3 ") Id3(f);
            else if (id == "LIST" && n is > 4 and < 1 << 20)
            {
                var b = new byte[n];
                f.ReadExactly(b);
                for (int at = 4; Is(b, 0, "INFO") && at + 8 < b.Length;)
                {
                    int size = BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(at + 4));
                    if (size < 0 || at + 8 + size > b.Length) break;
                    string? name = Encoding.ASCII.GetString(b, at, 4) switch { "INAM" => "title", "IART" => "artist", "IPRD" => "album", "IGNR" => "genre", "ITRK" => "track", "ICRD" => "year", _ => null };
                    if (name != null) Set(name, Encoding.UTF8.GetString(b, at + 8, size));
                    at += 8 + size + (size & 1);
                }
            }
            f.Position = next;
        }
    }

    // ---------------------------------------------------------------- FLAC and Ogg

    private void Flac(Stream f)
    {
        f.Position = 4;
        var h = new byte[4];
        bool last = false;
        while (!last)
        {
            f.ReadExactly(h);
            last = (h[0] & 0x80) != 0;
            int kind = h[0] & 0x7F, n = h[1] << 16 | h[2] << 8 | h[3];
            long next = f.Position + n;
            if (kind is 4 or 6) { var b = new byte[n]; f.ReadExactly(b); if (kind == 4) Comments(b); else FlacPicture(b); }
            f.Position = next;
        }
    }

    private void FlacPicture(byte[] b)
    {
        int at = 4;
        int Int() { int v = BinaryPrimitives.ReadInt32BigEndian(b.AsSpan(at)); at += 4; return v; }
        int kind = BinaryPrimitives.ReadInt32BigEndian(b);
        at += Int();
        at += Int();
        at += 16;
        int n = Int();
        Picture(b.AsSpan(at, Math.Min(n, b.Length - at)).ToArray(), kind == 3);
    }

    private void Comments(ReadOnlySpan<byte> b)
    {
        int at = 4 + BinaryPrimitives.ReadInt32LittleEndian(b);
        int count = BinaryPrimitives.ReadInt32LittleEndian(b[at..]);
        at += 4;
        for (int i = 0; i < count && at + 4 <= b.Length; i++)
        {
            int n = BinaryPrimitives.ReadInt32LittleEndian(b[at..]);
            at += 4;
            if (n < 0 || at + n > b.Length) break;
            var pair = Encoding.UTF8.GetString(b.Slice(at, n));
            at += n;
            int eq = pair.IndexOf('=');
            if (eq <= 0) continue;
            string key = pair[..eq].ToUpperInvariant(), value = pair[(eq + 1)..];
            string? name = key switch
            {
                "TITLE" => "title", "ARTIST" => "artist", "ALBUMARTIST" => "albumartist", "ALBUM" => "album", "GENRE" => "genre",
                "TRACKNUMBER" => "track", "DISCNUMBER" => "disc", "DATE" or "YEAR" => "year", "COMMENT" or "DESCRIPTION" => "comment", _ => null,
            };
            if (name == "year" && value.Length > 4) value = value[..4];
            if (name != null) Set(name, value);
            else if (key == "METADATA_BLOCK_PICTURE") FlacPicture(Convert.FromBase64String(value));
        }
    }

    private void Ogg(Stream f)
    {
        // The second packet of the first stream holds the comments; it may run over many pages.
        var packet = new MemoryStream();
        var h = new byte[27];
        int packets = 0;
        uint serial = 0;
        for (int page = 0; page < 4096 && packet.Length < MaxTag && f.Position + 27 < f.Length; page++)
        {
            f.ReadExactly(h);
            if (!Is(h, 0, "OggS")) return;
            uint id = BinaryPrimitives.ReadUInt32LittleEndian(h.AsSpan(14));
            if (page == 0) serial = id;
            var sizes = new byte[h[26]];
            f.ReadExactly(sizes);
            foreach (byte s in sizes)
            {
                var part = new byte[s];
                f.ReadExactly(part);
                if (id != serial) continue;
                if (packets == 1) packet.Write(part);
                if (s < 255 && ++packets == 2)
                {
                    var b = packet.ToArray();
                    if (Is(b, 0, "OpusTags")) Comments(b.AsSpan(8));
                    else if (Is(b, 1, "vorbis")) Comments(b.AsSpan(7));
                    return;
                }
            }
        }
    }

    // ---------------------------------------------------------------- MP4

    private void Mp4(Stream f, long end, string parent)
    {
        var h = new byte[16];
        while (f.Position + 8 <= end)
        {
            long start = f.Position;
            f.ReadExactly(h, 0, 8);
            long n = BinaryPrimitives.ReadUInt32BigEndian(h);
            string id = Encoding.Latin1.GetString(h, 4, 4);
            if (n == 1) { f.ReadExactly(h, 8, 8); n = (long)BinaryPrimitives.ReadUInt64BigEndian(h.AsSpan(8)); }
            long next = n == 0 ? end : start + n;
            if (next <= start || next > end) return;
            if (id is "moov" or "udta" or "ilst") Mp4(f, next, id);
            else if (id == "meta") { f.Position += 4; Mp4(f, next, id); }
            else if (parent == "ilst" && next - f.Position is > 16 and < MaxTag)
            {
                var b = new byte[next - f.Position];
                f.ReadExactly(b);
                if (Is(b, 4, "data")) Item(id, b.AsSpan(16, Math.Min(b.Length, BinaryPrimitives.ReadInt32BigEndian(b)) - 16).ToArray());
            }
            f.Position = next;
        }
    }

    private void Item(string id, byte[] b)
    {
        string? name = id switch
        {
            "\u00A9nam" => "title", "\u00A9ART" => "artist", "aART" => "albumartist", "\u00A9alb" => "album", "\u00A9gen" => "genre", "\u00A9day" => "year", "\u00A9cmt" => "comment", _ => null,
        };
        if (name != null) { var v = Encoding.UTF8.GetString(b); Set(name, name == "year" && v.Length > 4 ? v[..4] : v); }
        else if (id is "trkn" or "disk" && b.Length >= 4) Set(id == "trkn" ? "track" : "disc", (b[2] << 8 | b[3]).ToString());
        else if (id == "gnre" && b.Length >= 2 && (b[0] << 8 | b[1]) is > 0 and var g && g <= Genres.Length) Set("genre", Genres[g - 1]);
        else if (id == "covr") Picture(b, true);
    }
}
