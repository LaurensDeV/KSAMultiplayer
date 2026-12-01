using System.Reflection;
using System.Xml.Serialization;
using KSA;

namespace KSAMultiplayer;

/// <summary>
/// Every craft's crew in every game's roster: this game's own said to the server, and every other
/// game's put in KSA's roster here, so that a save of this game seats them all.
///
/// <para>KSA keeps who sits in a seat in the roster: <see cref="IVASeat"/> saves its kitten's name
/// only where <c>Universe.KittenRoster</c> finds it, and loading empties a seat whose kitten the
/// roster lacks. A game's roster is the world it joined plus what it hired since, and the server takes
/// its world from whichever game it asked last, so on ksamp.gg a craft crewed after the other player
/// joined came back from that player's save with nobody aboard. See <see cref="CrewList"/>.</para>
/// </summary>
internal static class Crews
{
    // Long enough that a crewed craft costs nothing much, short enough that a launch, a boarding or a
    // death is with the others within the time a crash would take to lose it.
    private const double LookEverySeconds = 2.0;

    // A kitten's entry changes every frame it is aboard anything -- its mission time -- and that is
    // worth saying now and then. Where it sits, and whether it lives, is said at once.
    private const double SayAgainEverySeconds = 60.0;

    // How long a kitten waits for the craft it is said to be aboard to be built here, to be put in its seat.
    private const double SeatWaitsSeconds = 120.0;

    private static XmlSerializer? _serializer;
    private static XmlSerializer Serializer => _serializer ??= new XmlSerializer(typeof(KittenRosterEntryData), XmlHelper.AttributeOverrides);

    // What a save carries of a kitten: the fields and settable properties it writes. What it leaves
    // out KSA works out again, as it does for a kitten loaded from a save.
    private static readonly FieldInfo[] Fields = [.. typeof(KittenRosterEntryData).GetFields(BindingFlags.Public | BindingFlags.Instance)
                                                       .Where(f => !f.IsInitOnly && f.GetCustomAttribute<XmlIgnoreAttribute>() is null)];
    private static readonly PropertyInfo[] Properties = [.. typeof(KittenRosterEntryData).GetProperties(BindingFlags.Public | BindingFlags.Instance)
                                                             .Where(p => p.CanRead && p.CanWrite && p.GetIndexParameters().Length == 0
                                                                         && p.GetCustomAttribute<XmlIgnoreAttribute>() is null)];

    // What this game last said of each kitten it has said anything of, and when.
    private static readonly Dictionary<string, (string Craft, short Seat, bool Kia, bool Retired, byte[] Entry, double At)> Said = new(StringComparer.Ordinal);

    // Kittens another game has aboard a craft not built here yet, waiting for it.
    private static readonly Dictionary<string, (CrewList.Kitten Kitten, double Since)> Unseated = new(StringComparer.Ordinal);

    private static double _lookedAt = double.NegativeInfinity;

    /// <summary>Everything this game knew of the last world's crews forgotten.</summary>
    public static void Forget()
    {
        Said.Clear();
        Unseated.Clear();
        _lookedAt = double.NegativeInfinity;
    }

    /// <summary>Each frame in the world: what the others said put in the roster, and this game's own crews said.</summary>
    public static void Play(Client c, Dictionary<string, Vehicle> here)
    {
        if (KSA.Universe.KittenRoster is not { } roster) return;
        double now = Sync.Wall();
        while (c.Crews.TryDequeue(out CrewList.Kitten? k)) Take(c, roster, here, k, now);
        foreach ((string name, (CrewList.Kitten kitten, double since)) in Unseated.ToArray())
        {
            if (now - since > SeatWaitsSeconds || Seat(roster, here, kitten)) Unseated.Remove(name);
        }
        if (now - _lookedAt < LookEverySeconds) return;
        _lookedAt = now;
        SayOwn(c, roster, here, now);
    }

    // ------------------------------------------------------------------ another game's word

    private static void Take(Client c, KittenRosterData roster, Dictionary<string, Vehicle> here, CrewList.Kitten k, double now)
    {
        try
        {
            KittenRosterEntryData? had = roster.Find(k.Name);
            // This game's own say: a kitten aboard a craft of this game's, or said to be aboard one
            // and here already. A game back from a crash has its own word sent back, and takes it only
            // for a kitten the world it loaded lost.
            if (had is not null && (Ours(c, here, had) || k.Craft.Length > 0 && c.OwnerOf(k.Craft) == c.Id)) return;
            if (Read(k.Entry) is not { } said || said.Name != k.Name)
            {
                Log.Warn($"{k.By}'s word of the kitten {k.Name} couldn't be read: left out of this roster");
                return;
            }
            // KSA's vehicle names here, which a craft renamed on a clash need not share with the world.
            if (k.Craft.Length > 0 && said.AssignedVehicleId != KittenRosterEntryData.EvaAssignmentId)
            {
                said.AssignedVehicleId = here.TryGetValue(k.Craft, out Vehicle? aboard) ? aboard.Id : k.Craft;
            }
            string was = had?.AssignedVehicleId ?? "";
            if (had is null)
            {
                said.NameHash = KeyHash.Make(said.Name.AsSpan());
                roster.Kittens.Add(said);
                Log.Info($"{k.Name} put in this roster as {k.By}'s game has it{(k.Craft.Length > 0 ? $", aboard {k.Craft}" : "")}");
            }
            else
            {
                Copy(said, had);
                if (was != had.AssignedVehicleId) Log.Info($"{k.Name} is {(k.Craft.Length > 0 ? $"aboard {k.Craft}" : "aboard nothing")} in {k.By}'s game, and so here");
            }
            Unseated.Remove(k.Name);
            if (k.Craft.Length > 0 && k.Seat >= 0 && !Seat(roster, here, k)) Unseated[k.Name] = (k, now);
        }
        catch (Exception e)
        {
            Log.Warn($"{k.By}'s word of the kitten {k.Name} couldn't be put in this roster: {e.GetBaseException().Message}");
        }
    }

    /// <summary>
    /// The kitten in the seat its owner's game has it in, where that seat is empty here. A craft
    /// built from its definition already has it; one this game loaded from a save lacking the kitten
    /// does not, and its owner's game would find it nobody's to fly.
    /// </summary>
    /// <returns>Whether there is nothing more to do: seated, or past seating.</returns>
    private static bool Seat(KittenRosterData roster, Dictionary<string, Vehicle> here, CrewList.Kitten k)
    {
        if (!here.TryGetValue(k.Craft, out Vehicle? v) || !World.IsAlive(v)) return false;
        if (roster.Find(k.Name) is not { Kia: false } kitten) return true;
        ReadOnlySpan<IVASeat> seats = v.Crew;
        for (int i = 0; i < seats.Length; i++) if (seats[i].AssignedKittenHash == kitten.NameHash) return true;
        if (k.Seat >= seats.Length || seats[k.Seat].AssignedKittenHash != KeyHash.Zero) return true;
        seats[k.Seat].AssignedKittenHash = kitten.NameHash;
        kitten.TransferToVehicle(v.Id);
        Log.Info($"seated {k.Name} in {k.Craft} again: the world this game loaded had that seat empty");
        return true;
    }

    private static void Copy(KittenRosterEntryData from, KittenRosterEntryData to)
    {
        foreach (FieldInfo f in Fields) f.SetValue(to, f.GetValue(from));
        foreach (PropertyInfo p in Properties) p.SetValue(to, p.GetValue(from));
    }

    private static KittenRosterEntryData? Read(byte[] packed)
    {
        using MemoryStream stream = new(Blob.Gunzip(packed));
        // As a craft's definition is read: another player's, and a document type can unpack without end.
        using global::System.Xml.XmlTextReader reader = new(stream)
        {
            WhitespaceHandling = global::System.Xml.WhitespaceHandling.Significant,
            Normalization = true,
            XmlResolver = null,
            DtdProcessing = global::System.Xml.DtdProcessing.Prohibit,
        };
        return Serializer.Deserialize(reader) as KittenRosterEntryData;
    }

    // ------------------------------------------------------------------ this game's word

    private static void SayOwn(Client c, KittenRosterData roster, Dictionary<string, Vehicle> here, double now)
    {
        Dictionary<string, Vehicle> byId = [];
        foreach (Vehicle v in here.Values) byId.TryAdd(v.Id, v);
        List<CrewList.Kitten> saying = [];
        foreach (KittenRosterEntryData kitten in roster.Kittens.ToArray())
        {
            try
            {
                if (Word(c, byId, kitten) is not { } word) continue;
                bool told = Said.TryGetValue(kitten.Name, out var last);
                bool moved = !told || last.Craft != word.Craft || last.Seat != word.Seat || last.Kia != kitten.Kia || last.Retired != kitten.Retired;
                if (!moved && now - last.At < SayAgainEverySeconds) continue;
                byte[] entry = Write(kitten);
                if (entry.Length > CrewList.EntryMostBytes) continue;
                if (!moved && last.Entry.AsSpan().SequenceEqual(entry)) continue;
                Said[kitten.Name] = (word.Craft, word.Seat, kitten.Kia, kitten.Retired, entry, now);
                saying.Add(word with { Entry = entry });
            }
            catch (Exception e)
            {
                Log.Warn($"the kitten {kitten.Name} couldn't be written down for the others: {e.GetBaseException().Message}");
            }
        }
        c.SayCrews(saying);
    }

    /// <summary>
    /// Where this game says a kitten is, or null where it is not this game's to say: aboard a craft of
    /// this game's, or out of one onto nothing -- home, dead, or its craft gone -- after this game
    /// said it aboard. A spare in the roster nobody has flown is nobody's word.
    /// </summary>
    private static CrewList.Kitten? Word(Client c, Dictionary<string, Vehicle> byId, KittenRosterEntryData kitten)
    {
        string id = kitten.AssignedVehicleId == KittenRosterEntryData.EvaAssignmentId ? kitten.Name : kitten.AssignedVehicleId;
        if (id.Length > 0 && byId.TryGetValue(id, out Vehicle? v) && World.IsAlive(v))
        {
            string key = Sync.KeyOf(v);
            if (c.OwnerOf(key) != c.Id) return null;
            short seat = CrewList.NoSeat;
            ReadOnlySpan<IVASeat> seats = v.Crew;
            for (int i = 0; i < seats.Length; i++)
            {
                if (seats[i].AssignedKittenHash == kitten.NameHash) seat = (short)i;
            }
            return new CrewList.Kitten(kitten.Name, key, seat, "", 0, []);
        }
        return Said.ContainsKey(kitten.Name) ? new CrewList.Kitten(kitten.Name, "", CrewList.NoSeat, "", 0, []) : null;
    }

    private static bool Ours(Client c, Dictionary<string, Vehicle> here, KittenRosterEntryData kitten)
    {
        string id = kitten.AssignedVehicleId == KittenRosterEntryData.EvaAssignmentId ? kitten.Name : kitten.AssignedVehicleId;
        if (id.Length == 0) return false;
        foreach ((string key, Vehicle v) in here)
        {
            if (v.Id == id) return c.OwnerOf(key) == c.Id;
        }
        return false;
    }

    private static byte[] Write(KittenRosterEntryData kitten)
    {
        using MemoryStream stream = new();
        XmlHelper.SerializeWithoutNaN(Serializer, kitten, stream);
        return Blob.Gzip(stream.ToArray());
    }
}
