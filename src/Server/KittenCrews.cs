namespace KSAMultiplayer.Server;

/// <summary>
/// Every kitten a game has said crews one of its craft, newest word of each, for every other game's
/// roster: see <see cref="CrewList"/>.
///
/// <para>Only in memory. The world a game saves carries the crews once every game holds them, so a
/// restart has them from the world; and a world loaded or started fresh is one whose kittens these
/// are not, so it begins with none.</para>
/// </summary>
public sealed class KittenCrews
{
    private readonly Dictionary<string, CrewList.Kitten> _kittens = new(StringComparer.Ordinal);
    private uint _stamp;

    public IReadOnlyCollection<CrewList.Kitten> Kittens => _kittens.Values;

    public void Clear() => _kittens.Clear();

    /// <summary>
    /// What a player's game said of its kittens, taken where it is theirs to say, and stamped as said
    /// by them. A kitten aboard a craft is its owner's to say. One said to be aboard nothing -- home,
    /// dead, or its craft gone -- is the word of the game that last had it, or of anybody once that
    /// craft is nobody's: a game whose crew was handed back to the roster has no craft left to own.
    /// </summary>
    /// <param name="ownerOf">Who has a craft, by its key; 0 for nobody, or a craft the world does not have.</param>
    /// <returns>The kittens that changed, in the order said.</returns>
    public List<CrewList.Kitten> Take(IEnumerable<CrewList.Kitten> said, byte player, string name, Func<string, byte> ownerOf, out int refused)
    {
        List<CrewList.Kitten> changed = [];
        refused = 0;
        foreach (CrewList.Kitten k in said)
        {
            _kittens.TryGetValue(k.Name, out CrewList.Kitten? had);
            bool theirs = k.Craft.Length > 0
                ? ownerOf(k.Craft) == player
                : had is null || had.By == name || had.Craft.Length > 0 && ownerOf(had.Craft) == 0;
            if (!theirs || had is null && _kittens.Count >= CrewList.Most)
            {
                refused++;
                continue;
            }
            if (had is not null && had.Says(k) && had.By == name) continue;
            CrewList.Kitten stamped = k with { By = name, Stamp = ++_stamp };
            _kittens[k.Name] = stamped;
            changed.Add(stamped);
        }
        return changed;
    }
}
