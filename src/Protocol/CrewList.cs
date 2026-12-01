using System.Text;

namespace KSAMultiplayer;

/// <summary>
/// The kittens crewing the world's craft, each as its owner's game has it in KSA's roster: what every
/// other game puts in its own roster, so that whichever game's save the server takes still seats them.
///
/// <para>KSA keeps a crew in the roster and nowhere else: a seat is saved by the kitten's name only
/// while the saving game's roster holds that kitten, and loading empties a seat whose kitten it does
/// not hold. Each game's roster is the world it joined plus the kittens it hired itself, and the
/// save comes from whichever game the server asked last -- so a craft crewed after another game
/// joined came back from that game's save with nobody aboard.</para>
///
/// <para>A game sends the kittens of the craft it owns, and the server passes each on as said by
/// that player. The roster entry is KSA's XML, gzipped, and the server never reads it.</para>
/// </summary>
public static class CrewList
{
    /// <summary>The most kittens a server keeps, and the most one list carries.</summary>
    public const int Most = 2000;

    /// <summary>The most one kitten's packed roster entry may be: a long-serving kitten's is a few hundred bytes.</summary>
    public const int EntryMostBytes = 16 * 1024;

    /// <summary>Where a kitten has no seat: at home, dead, or out on EVA as a craft of its own.</summary>
    public const short NoSeat = -1;

    private const byte Form = 1;

    /// <summary>One kitten.</summary>
    /// <param name="Name">The kitten's name, which is what KSA's roster knows it by.</param>
    /// <param name="Craft">The craft it is aboard, or is on EVA as, by the name the world knows it by; nothing for a kitten at home or dead.</param>
    /// <param name="Seat">Which of the craft's seats, counted as KSA lists them; <see cref="NoSeat"/> for none.</param>
    /// <param name="By">The player whose game said it, as the server knows them; nothing from a game.</param>
    /// <param name="Stamp">The server's count of what it has been told, so a game never takes an older word over a newer.</param>
    /// <param name="Entry">KSA's roster entry for the kitten, gzipped XML.</param>
    public sealed record Kitten(string Name, string Craft, short Seat, string By, uint Stamp, byte[] Entry)
    {
        /// <summary>Whether two words about a kitten say the same, whoever said them and whenever.</summary>
        public bool Says(Kitten other) =>
            Name == other.Name && Craft == other.Craft && Seat == other.Seat && Entry.AsSpan().SequenceEqual(other.Entry);
    }

    public static byte[] Encode(IEnumerable<Kitten> kittens)
    {
        Kitten[] all = [.. kittens.Take(Most)];
        using MemoryStream m = new();
        using BinaryWriter w = new(m, Encoding.UTF8);
        w.Write(Form);
        w.Write((ushort)all.Length);
        foreach (Kitten k in all)
        {
            w.Write(k.Name);
            w.Write(k.Craft);
            w.Write(k.Seat);
            w.Write(k.By);
            w.Write(k.Stamp);
            w.Write(k.Entry.Length);
            w.Write(k.Entry);
        }
        w.Flush();
        return m.ToArray();
    }

    /// <summary>
    /// The list read back, or null for one cut short or in a form this does not know. A kitten with no
    /// name, or an entry past <see cref="EntryMostBytes"/>, is left out rather than spoiling the rest.
    /// </summary>
    public static Kitten[]? Decode(byte[] data)
    {
        try
        {
            using BinaryReader r = new(new MemoryStream(data), Encoding.UTF8);
            if (r.ReadByte() != Form) return null;
            int count = Math.Min((int)r.ReadUInt16(), Most);
            List<Kitten> all = new(count);
            for (int i = 0; i < count; i++)
            {
                string name = Wire.Clip(r.ReadString(), Wire.KeyChars).Trim();
                string craft = Wire.Clip(r.ReadString(), Wire.KeyChars).Trim();
                short seat = r.ReadInt16();
                string by = Wire.Clip(r.ReadString(), Wire.NameChars * 2);
                uint stamp = r.ReadUInt32();
                int length = r.ReadInt32();
                if (length < 0 || length > data.Length) return null;
                byte[] entry = r.ReadBytes(length);
                if (entry.Length != length) return null;
                if (name.Length == 0 || length == 0 || length > EntryMostBytes) continue;
                all.Add(new Kitten(name, craft, seat < 0 ? NoSeat : seat, by, stamp, entry));
            }
            return [.. all];
        }
        catch (Exception e) when (e is EndOfStreamException or FormatException or DecoderFallbackException or IOException)
        {
            return null;
        }
    }
}
