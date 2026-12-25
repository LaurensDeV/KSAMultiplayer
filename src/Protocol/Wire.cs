using System.Buffers.Binary;
using System.Text;

namespace KSAMultiplayer;

/// <summary>A position or velocity in doubles: the server has no KSA, so none of its vector types.</summary>
public readonly record struct Vec3(double X, double Y, double Z)
{
    public static readonly Vec3 Zero = new(0, 0, 0);
    public static Vec3 operator +(Vec3 a, Vec3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static Vec3 operator -(Vec3 a, Vec3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static Vec3 operator *(Vec3 a, double k) => new(a.X * k, a.Y * k, a.Z * k);
    public double Length => Math.Sqrt((X * X) + (Y * Y) + (Z * Z));
    public bool IsFinite => double.IsFinite(X) && double.IsFinite(Y) && double.IsFinite(Z);
}

/// <summary>An attitude as a unit quaternion.</summary>
public readonly record struct Quat(double X, double Y, double Z, double W)
{
    public static readonly Quat Identity = new(0, 0, 0, 1);
    public bool IsFinite => double.IsFinite(X) && double.IsFinite(Y) && double.IsFinite(Z) && double.IsFinite(W);
    public double LengthSquared => (X * X) + (Y * Y) + (Z * Z) + (W * W);

    public Quat Normalized()
    {
        double n = Math.Sqrt(LengthSquared);
        return n > 0 ? new Quat(X / n, Y / n, Z / n, W / n) : Identity;
    }

    /// <summary>The shortest-path blend from a to b, for drawing a craft between two states.</summary>
    /// <summary>
    /// Two rotations one after the other: <paramref name="by"/> applied in the body's own frame and
    /// then <paramref name="a"/>, which is the order an attitude is turned by a body-frame spin.
    /// </summary>
    public static Quat operator *(Quat a, Quat by) => new(
        (a.W * by.X) + (a.X * by.W) + (a.Y * by.Z) - (a.Z * by.Y),
        (a.W * by.Y) - (a.X * by.Z) + (a.Y * by.W) + (a.Z * by.X),
        (a.W * by.Z) + (a.X * by.Y) - (a.Y * by.X) + (a.Z * by.W),
        (a.W * by.W) - (a.X * by.X) - (a.Y * by.Y) - (a.Z * by.Z));

    /// <summary>
    /// The turn an angular velocity makes in a time: a rotation about the direction of
    /// <paramref name="spin"/>, at its length in radians a second, for <paramref name="seconds"/>.
    /// </summary>
    public static Quat Turn(Vec3 spin, double seconds)
    {
        double rate = spin.Length;
        double angle = rate * seconds;
        // Nothing to turn by, and nothing to divide by either.
        if (!(angle > 1e-12)) return Identity;
        double half = angle * 0.5, k = Math.Sin(half) / rate;
        return new Quat(spin.X * k, spin.Y * k, spin.Z * k, Math.Cos(half));
    }

    public static Quat Slerp(Quat a, Quat b, double t)
    {
        double dot = (a.X * b.X) + (a.Y * b.Y) + (a.Z * b.Z) + (a.W * b.W);
        if (dot < 0)
        {
            b = new Quat(-b.X, -b.Y, -b.Z, -b.W);
            dot = -dot;
        }
        if (dot > 0.9995)
        {
            return new Quat(a.X + ((b.X - a.X) * t), a.Y + ((b.Y - a.Y) * t), a.Z + ((b.Z - a.Z) * t), a.W + ((b.W - a.W) * t)).Normalized();
        }
        double theta = Math.Acos(dot), s = Math.Sin(theta);
        double wa = Math.Sin((1 - t) * theta) / s, wb = Math.Sin(t * theta) / s;
        return new Quat((a.X * wa) + (b.X * wb), (a.Y * wa) + (b.Y * wb), (a.Z * wa) + (b.Z * wb), (a.W * wa) + (b.W * wb));
    }
}

/// <summary>
/// What the games and the server say, as UDP datagrams: a mark and a version, so anything else is
/// dropped, a kind, and the body. Little-endian throughout.
///
/// <para>Nothing small is resent: a state is stale before a resend would come. What has to arrive
/// either goes as a <see cref="Transfer"/>, which asks for its lost pieces again, or is repeated
/// until it is answered or superseded.</para>
/// </summary>
public static class Wire
{
    /// <summary>
    /// Changed whenever what a datagram means changes: a game speaking another version is refused by
    /// name.
    ///
    /// <para>It is also the only way to say "everybody moves together", and 13 and 14 were both that
    /// rather than a change to the wire: 12, 13 and 14 carry identical datagrams.</para>
    ///
    /// <para>13 was for fixes one straggler could undo for the room -- an old mod asks everybody to
    /// pause each time its player opens the vehicle editor, and describes a craft coming apart
    /// twenty times over for the rest to rebuild.</para>
    ///
    /// <para>14 is for the launchpads, which are the other way round: they are laid out by each game
    /// from its own content, so a game without them has no landmark where another game just launched.
    /// KSA gives a craft within a pad's footprint <c>GroundOffset + SurfaceHeight</c> and everything
    /// else nothing, so the same craft stands on concrete in one world and sunk in the grass in the
    /// next, with no pad under it and nothing for its physics to rest on. The shape of the shared
    /// world changed without a byte of the wire changing, which is the case this number is for.</para>
    ///
    /// <para>15 is the same test again. A game of 14 launching from the launch menu puts its craft
    /// on a site's own pad however many are standing there, so two craft overlap and everybody
    /// watches them go up; and a game of 14 tears another player's craft down and builds it again
    /// every time it changes shape, which drops exploding copies into its world whose pieces it
    /// then adopts and sends to everyone as craft of its own. Both are one game making a mess the
    /// rest have to look at.</para>
    ///
    /// <para>16 is the rest of that one, found by staging a rocket apart with two games watching.
    /// A game of 15 keeps every piece its own copy of another player's rocket sheds: it is right not
    /// to claim them, since they are nearer that player's craft than its own, but it leaves them
    /// standing. Nothing drives them, the owner's sweep does not name them, and they are in physics.
    /// Twenty of a world's thirty-seven craft were that, and where the distance went the other way
    /// -- two players at one launch site -- the same pieces were claimed and sent to everybody
    /// instead. A game that does not read a name as saying what it came off cannot tell either
    /// from the launch its own player just made.</para>
    ///
    /// <para>17 does change the datagrams: a hello and a welcome each carry a cookie, because a
    /// server would otherwise hold a place on its roster for any address a datagram claims to come
    /// from. It also follows a review of the whole protocol, and a game of 16 in the room still
    /// takes a roster round it only half received and tells its player that somebody else is flying
    /// their craft.</para>
    ///
    /// <para>18 carries the datagrams of 17 unchanged and moves for the usual reason: a game of 17
    /// makes a mess the rest have to look at. It can ask the whole room to run at ten times speed
    /// from inside its own pause menu, where it sees none of it and is not running at it itself. And
    /// every craft it claimed on one frame sends on one frame for ever, so sixty fragments of a
    /// broken rocket arrive as a burst twice a second whose losses fall together -- which is what
    /// runs a craft past the end of what the others can carry it on from, in their worlds rather
    /// than its own.</para>
    ///
    /// <para>19 has a welcome say which system the server's world is in and which mods it wants, the
    /// cookie's included, so a game can ask both before it has a universe: start in the right system,
    /// and be told what to enable while there is still a start screen to do it from. KSA reads its
    /// mods once, at startup, so a mod a player learns about after a world has loaded costs them a
    /// restart. A refusal grew with the same reasoning, from 200 characters to 600, since the one
    /// worth reading names every mod that is missing.</para>
    ///
    /// <para>20 adds <see cref="Alive"/>, which a game sends off its own thread while its frame loop
    /// is stalled. Before it, ten seconds of stutter read as a player who had gone, and a game that
    /// hitched on a rebuild was thrown out of a world it was still in.</para>
    ///
    /// <para>21 is KSA 2026.11.10.5801 rather than anything of this protocol's own: a craft
    /// definition is KSA's own serialisation of one, and that build drops the <c>ResourceManager</c>
    /// element from it. The build each player runs is checked too, but only when the world says
    /// which build it is -- a world the server carries records none, so nothing else would stop a
    /// game on either side of the change from building another's craft from a definition it reads
    /// differently.</para>
    ///
    /// <para>22 is the ground at a launch site, which this mod now levels out to where it puts its
    /// own pads. Nothing of the protocol changed and nothing of the terrain crosses the wire: each
    /// game works it out from the same content and arrives at the same answer. That is exactly why
    /// it has to be gated here -- a game that had not, sharing a world with games that had, would
    /// place every craft at a launch site against ground of a different shape, and at Vandenberg,
    /// where the levelling is 52 m deep, another player's rocket would stand buried in a hillside
    /// that is not there for anybody else.</para>
    ///
    /// <para>23 has a welcome carry how many players are on a server, the most it takes, whether it
    /// wants a password and which KSA build it wants. All of it was already known to a server and
    /// said nowhere a game could read it before joining: the player count only in its own console,
    /// the most players only in the refusal for being the one over it, and the build only by being
    /// refused for the wrong one. A list of servers is unreadable without them -- a row with no
    /// player count is half a row, and a row that cannot say "needs KSA 2026.11.10.5801" sends a
    /// player to find that out by being thrown out.</para>
    ///
    /// <para>26 adds <see cref="Ask"/> and <see cref="Facts"/>, which are read whatever version they
    /// are stamped with: see <see cref="ProbeVersion"/>, and a <see cref="Welcome"/> ends with what
    /// the server's operator calls it. No other datagram changed. The number moves
    /// so that a server from before them answers an ask the way it answers anything of another
    /// version, by saying which it speaks; left at 25, such a server would drop the ask as a kind it
    /// does not know, and an old server would read on every list as an unreachable one.</para>
    ///
    /// <para>27 is three things, two of which every game in a world has to agree on. A
    /// <see cref="Clock"/> carries whether life support and radiation are on, which each game
    /// otherwise takes from its own settings: in a room where they differ, one player's kittens
    /// starve in a craft another is flying. And a <see cref="Swept"/> says which state of the list
    /// of craft not to clear it was made against (<see cref="ProtectedList"/>). Every game sweeps
    /// its own world, so a game that does not know the list sweeps a station the operator protected
    /// -- and if it is the one asked for the save that follows a sweep, the station is gone from
    /// the server too.</para>
    ///
    /// <para>The third is an <see cref="Op"/> said until it is said back, where it was said once.
    /// No byte of it moved, and the number would move for it alone: a game from before says nothing
    /// back, so a server would hand it the same token twice a second for as long as it stayed, to
    /// be written to disk each time, and would never retire the token it replaced.</para>
    ///
    /// <para>28 adds <see cref="StateFlags.Editing"/>: a player in the vehicle editor keeps the
    /// shared clock now, and the craft they were flying is held where it was until they come out.
    /// A game of 27 would read that craft as one hanging in the air for no reason, and its own
    /// player's editor would still stop its world and leave it behind the room. 28 is also where a
    /// <see cref="Swept"/> naming a protected craft in full stopped taking it: a game of 27 would
    /// still take it from its own world, and the station the server kept would be missing there.</para>
    ///
    /// <para>30 is logging in with Discord: a welcome that admits a player ends with a nonce for
    /// this join, and a game logged in with Discord hands the server its certificate and a
    /// signature over that nonce (<see cref="DiscordProof"/>), which the server answers with who
    /// that is (<see cref="DiscordUser"/>).</para>
    ///
    /// <para>31 is the operator: <see cref="Role.Operator"/> in an <see cref="Op"/>, and the server's
    /// log sent to one who asks for it as a <see cref="BlobKind.Log"/>.</para>
    ///
    /// <para>32 is <see cref="Claim.Undocked"/>. <see cref="Closing"/> came later without moving
    /// it: a game that does not know the kind drops it and still gets the goodbye.</para>
    ///
    /// <para>33 is the two things a <see cref="Swept"/> may leave: <see cref="Swept.Debris"/>, a sweep
    /// of debris alone, which a game of 32 would read as one of everything nobody is flying; and
    /// <see cref="Swept.Spared"/>, which a game of 32 would sweep as well, taking out of its world
    /// what every other game keeps.</para>
    ///
    /// <para>34 is <see cref="LogsWanted"/>. A game of 33 would drop it and still play, and the test
    /// server asks every game in it for its logs; one that never answers is one nobody can diagnose,
    /// so the version moves and it is told to update instead.</para>
    ///
    /// <para>35 is <see cref="Player.Watching"/> on every row of a <see cref="Roster"/>, which a game
    /// of 34 would read as the start of the next row; <see cref="Give"/>; and
    /// <see cref="State.Thrusters"/>.</para>
    ///
    /// <para>36 is <see cref="Away"/> as the owner of a craft, which a game of 35 would look up as a
    /// player and treat as nobody's, taking a craft kept for somebody coming back.</para>
    ///
    /// <para>37 is KSA 2026.11.25.5949's craft definition, which may carry the places a craft has
    /// arrived at (<c>At</c>). No datagram changed, but a craft's blob is no longer the same thing.</para>
    ///
    /// <para>38 is <see cref="State.Engines"/>, which a game of 37 would read as nothing and so draw
    /// every engine of a copy whose staging is not its owner's; <see cref="Ping.Editing"/>; and
    /// <see cref="Player.Editing"/> on every row of a <see cref="Roster"/>.</para>
    ///
    /// <para>39 is <see cref="Died"/> and the <see cref="MemorialList"/> it is answered with. A game
    /// of 38 would play on and never say a kitten died, and a death nobody says is one the memorial
    /// names nobody for: the room cannot tell that game's player from a kitten lost to a cause.</para>
    ///
    /// <para>40 is <see cref="State.DeltaV"/>, <see cref="State.Propellant"/> and
    /// <see cref="State.ThrustWeight"/>, which a game of 39 would read past the end of a state.</para>
    ///
    /// <para>41 is a <see cref="NoWorld"/> from a game that has taken a craft down to build it again,
    /// and a craft owned by <see cref="Away"/> that is never taken down. A game of 40 would hand over
    /// a save without such a craft, and take down one kept for a player who has left, which it cannot
    /// build back: on ksamp.gg that was a station gone from the world for good.</para>
    ///
    /// <para>42 is a <see cref="Bye"/> from a game that has lost word of the server, and a hello
    /// from the address of a seat only its keepalive holds taken as that game coming back. A game of
    /// 41 keeps the oldest of what came while its frame loop stood still, leaves the world when the
    /// loop comes back, and joins again beside its own seat.</para>
    ///
    /// <para>43 is a <see cref="WarpStop"/>: KSA dropping out of warp for a craft running low on power
    /// or on what its crew breathes, drinks and eats, put to the server, which stops the room's warp
    /// for the kinds its settings say. A game of 42 says nothing, and its player's crew starves
    /// through a warp the server would have stopped for them.</para>
    ///
    /// <para>44 is the <see cref="CrewList"/>, a blob of a seventh kind. A game of 43 keeps no other
    /// player's crew in its roster, and its save hands the world back with their craft empty.</para>
    ///
    /// <para>45 is KSA 2026.12.7.6067, as 21 was 5801: a craft definition now carries whether its
    /// mission was edited and corrects itself, and which mission step a burn belongs to and whether
    /// it is uploaded. A game of 44 is on an older KSA and drops them.</para>
    ///
    /// <para>46 is a <see cref="NoWorld"/> that holds its sender off being asked for a save for
    /// 30 s, from a game that takes a craft lost inside a body out of its world rather than refuse
    /// every save while it is there. A game of 45 refuses while any copy is lost in it.</para>
    ///
    /// <para>47 is KSA 2026.12.16.6121, as 21 was 5801: a burn in a craft definition now carries when
    /// a change to it or its deletion arrives on board, and what it was before that change, in place
    /// of whether it is uploaded. A game of 46 is on an older KSA and drops them.</para>
    /// </summary>
    public const ushort Version = 47;

    /// <summary>
    /// The owner of a craft kept for a player who has just left, until they come back or it lapses.
    /// No player is given it: a server takes at most 250.
    /// </summary>
    public const byte Away = 255;

    /// <summary>
    /// The version of <see cref="Ask"/> and <see cref="Facts"/> alone, in the first byte of each.
    ///
    /// <para>Apart from <see cref="Version"/> because what a list of servers reads is a different
    /// promise from what a game in a session reads. <see cref="Version"/> moves whenever the shared
    /// world changes shape, which is most releases and often without a byte of the wire changing;
    /// while a list was read through a hello and a welcome, every such move emptied every directory
    /// built before it, though neither datagram had changed. A directory is run by somebody else
    /// and is updated when they get to it.</para>
    ///
    /// <para>So these two are read by their kind, before the version is looked at, and this moves
    /// only when what is already in a <see cref="Facts"/> changes place or meaning. A field added
    /// at the end is not that: a reader stops at the last field it knows.</para>
    /// </summary>
    public const byte ProbeVersion = 1;

    /// <summary>The most characters of a server's optional mods: a few, each changing one player's own game.</summary>
    public const int OptionalChars = 255;

    /// <summary>
    /// How long an <see cref="Ask"/> is, padding included, and so the most a <see cref="Facts"/> is
    /// ever answered with.
    ///
    /// <para>An ask is answered to an address the server has never heard from, which is whatever
    /// address the datagram claimed. Answered with more than it cost to send, a server is a
    /// reflector; padded to this, it sends a stranger no more than the stranger sent it. 1,200 is
    /// under what any path carries without splitting a datagram.</para>
    /// </summary>
    public const int AskBytes = 1200;

    /// <summary>
    /// The port a server listens on unless it is given another. Under 32768, where Linux begins
    /// handing ports out for its own use, and so under Windows' 49152 too: a port in that range is
    /// another program's by chance on some machines, and a server there cannot listen.
    /// </summary>
    public const int DefaultPort = 28500;

    /// <summary>
    /// The port every server listened on before <see cref="DefaultPort"/>, and every one set up
    /// before still does: its port is written in its settings, and in somebody's firewall. An
    /// address with no port in it means either, and <see cref="Ports"/> asks which. To a game from
    /// before, it means this one alone, so a list anybody reads leaves a port unsaid only for this.
    /// </summary>
    public const int LegacyPort = 50100;

    public const int BufferBytes = 8192;
    public const int NameChars = 24;
    public const int KeyChars = 96;

    /// <summary>The longest name a mod's channel may have, and the most one of its words about a craft may weigh.</summary>
    public const int ChannelChars = 48, ExtraBytes = 128;
    public const int ChatChars = 200;

    /// <summary>The most a <see cref="Note"/> says: a line of a game's own log, which is longer than anything typed.</summary>
    public const int NoteChars = 600;

    /// <summary>The longest an admin's token is: 32 random bytes in base64url come to 43 characters.</summary>
    public const int TokenChars = 64;

    /// <summary>The longest a join cookie is: 16 bytes in base64url come to 22 characters.</summary>
    public const int CookieChars = 32;

    /// <summary>
    /// The most characters a refusal carries. Long enough to name every mod a world wants and the
    /// player has not: a refusal nobody can act on is the whole reason this is not 200.
    /// </summary>
    public const int RefusedChars = 600;

    /// <summary>
    /// The most characters of the world's mod list a welcome carries, which is fewer than the hello's
    /// 4,000 on purpose.
    ///
    /// <para>The welcome that carries it is the cookie's, answered to an address the server has not
    /// heard from before, so its size is an amplifier aimed at whoever a datagram claims to be from.
    /// A hello is about 140 bytes; this keeps the answer near 470 rather than 4,400, which is a
    /// reflector nobody wants. Twenty mod ids fit, the authoritative comparison happens at the real
    /// handshake, and a list longer than this is clipped rather than refused.</para>
    ///
    /// <para>The player count, the most players, the flags and the build added in version 23 come to
    /// about twenty bytes of that, taking the factor from roughly 3.2 to 3.4. Anything further put
    /// in a welcome is spent out of the same budget, and a field worth fewer bytes than it costs
    /// reflection belongs in a datagram only a joined player gets.</para>
    /// </summary>
    public const int ProbeModsChars = 300;

    /// <summary>
    /// The longest name a server is known by to whatever keeps a list of its mods: see
    /// <see cref="ModLink"/>, which puts six characters before it and has sixty-four in all.
    /// </summary>
    public const int IdChars = 58;

    /// <summary>The most entries one <see cref="Owners"/> carries.</summary>
    public const int OwnersPerPage = 40;

    /// <summary>
    /// The most of a datagram one <see cref="Owners"/> page may fill, leaving room for its header.
    ///
    /// <para>Because a count of entries is not a size. A key is clipped to <see cref="KeyChars"/>
    /// *characters* and may still be 255 *bytes* -- 85 of most of the world's writing systems -- so
    /// forty of them came to 10 KB in an 8 KB buffer and the write threw at the thirty-second. It
    /// threw from outside the socket's own guard, unwinding past the line that says when to send the
    /// next roster, so every tick after it threw in the same place: a server that went on reading
    /// datagrams and reaping sessions while never again sending a clock or pumping a transfer.</para>
    /// </summary>
    public const int OwnersBudgetBytes = BufferBytes - 512;

    /// <summary>What one owners entry costs in a datagram: a length byte, the key, the owner, and how it is held.</summary>
    public static int OwnerBytes(string key) =>
        3 + Math.Min(255, System.Text.Encoding.UTF8.GetByteCount(key));

    /// <summary>The most pieces one <see cref="Need"/> asks for.</summary>
    public const int MostNeeded = 400;

    private static ReadOnlySpan<byte> Mark => "KSMP"u8;

    public enum Kind : byte
    {
        Hello = 1,
        Welcome = 2,
        Roster = 3,
        Bye = 4,
        Ping = 5,
        Pong = 6,
        Clock = 7,
        Chunk = 8,
        Need = 9,
        Got = 10,
        Loaded = 11,
        State = 12,
        Claim = 13,
        Owners = 14,
        Gone = 15,
        Chat = 16,
        Snapshot = 17,
        Rename = 18,
        WarpAsk = 19,
        WarpVote = 20,
        Warp = 21,
        NoWorld = 22,
        Swept = 23,
        Command = 24,
        Op = 25,
        Alive = 26,
        Dock = 27,
        Extra = 28,
        Ask = 29,
        Facts = 30,
        Note = 31,
        Name = 32,
        DiscordProof = 33,
        DiscordUser = 34,
        Closing = 35,
        LogsWanted = 36,
        Give = 37,
        Died = 38,
        WarpStop = 39,
    }

    /// <summary>What KSA dropped out of warp for, as the server's settings tell the kinds apart.</summary>
    public enum WarpStopFor : byte
    {
        /// <summary>A probe core's power running out, or a probe out of control without it.</summary>
        Power = 1,

        /// <summary>Air, water or food running out, or a kitten impaired for want of one.</summary>
        LifeSupport = 2,
    }

    /// <summary>Where a warp has got to: nobody has asked, somebody has and is waiting, or it is running.</summary>
    public enum WarpPhase : byte
    {
        None = 0,
        Asking = 1,
        Running = 2,
    }

    /// <summary>What a server says of itself in a welcome past the plain fields, so the next one of these costs no bytes.</summary>
    [Flags]
    public enum WelcomeFlags : byte
    {
        None = 0,

        /// <summary>A password is wanted: a list of servers says so on the row rather than letting a player find out by being refused.</summary>
        Password = 1,
    }

    public abstract record Message(Kind Kind);

    /// <param name="Mods">Every mod the game has enabled, comma separated: a world holding a part of one it lacks does not load.</param>
    /// <param name="System">The celestial system being played, such as the whole of Sol or Earth and its Moon alone: a world of one is not a world of the other.</param>
    /// <param name="Token">What an admin was given last time, kept by that game and offered again here; empty from anybody else.</param>
    /// <param name="Cookie">What the server last answered this game's hello with, or empty on the
    /// first one. The server will not hold a place for an address until it has said something that
    /// address has sent back, since nothing else about a datagram says where it really came
    /// from.</param>
    /// <param name="Sessions">Whether this game says a session's word back: read from the end of the
    /// datagram, which a game from before it does not write and a server from before it does not read.</param>
    public sealed record Hello(string Name, string KsaBuild, string Mods, string System, string Password, string Token, string Cookie = "", bool Sessions = false) : Message(Kind.Hello);

    /// <param name="Id">The number the player is known by from now, or zero with <paramref name="Refused"/> saying why.</param>
    /// <param name="HasWorld">Whether the server has a world to send; without one this player's open world becomes it.</param>
    /// <param name="Cookie">A word to say again in the next hello, when the server has not yet heard
    /// anything from this address that it chose itself. Empty on a welcome that admits or refuses.</param>
    /// <param name="Mods">The mods the server's world wants, comma separated; empty when it asks none.</param>
    /// <param name="Players">How many players are on the server now, and <paramref name="MaxPlayers"/> the most it takes. Both are nothing to a game that has joined, which has a roster; they are what a list of servers is read for.</param>
    /// <param name="LinkId">What the operator calls this server where a name that never changes is wanted, empty when they have not said: see <see cref="ModLink"/>.</param>
    /// <param name="KsaBuild">The build this server's world wants, empty when it wants whichever it is given. On a row of a list because a game cannot change its own build without being started again, so this is the one thing a player has to act on before clicking rather than after.</param>
    /// <param name="Session">A word only this player and the server know, on a welcome that admits a
    /// game that said it says one back: its commands and its goodbye carry it from then, and the
    /// server's goodbye to it. A datagram says where it is from and nothing shows it, so without this
    /// a command with an admin's address written on it was the admin's. Read from the end of the
    /// datagram, and empty to and from a game or a server from before it.</param>
    /// <param name="Discord">What a game logged in with Discord signs to prove it at this join
    /// (<see cref="KSAMultiplayer.Discord.Proof"/>), empty where this server takes no Discord logins. Only on a
    /// welcome that admits a player: one that carries a cookie goes to an address nothing has
    /// vouched for, and is kept as small as it can be.</param>
    /// <param name="Optional">The mods a player may have enabled or not, comma separated, which
    /// <paramref name="Mods"/> does not name. Read from the end of the datagram, after a
    /// <paramref name="Session"/> written empty where there is none, so a game from before it reads
    /// every other field as it did and takes these mods for ones the server does not run.</param>
    public sealed record Welcome(byte Id, string Refused, string ServerName, bool HasWorld, string Cookie = "", string System = "", string Mods = "",
                                 byte Players = 0, byte MaxPlayers = 0, WelcomeFlags Flags = WelcomeFlags.None, string KsaBuild = "",
                                 string LinkId = "", string Discord = "", string Session = "", string Optional = "") : Message(Kind.Welcome);

    /// <summary>
    /// What is this server? Asked by a list of servers, of an address it knows nothing else about,
    /// and answered with a <see cref="Facts"/>. Padded to <see cref="AskBytes"/> on the wire.
    /// </summary>
    /// <param name="Probe">The <see cref="ProbeVersion"/> of whoever asks.</param>
    public sealed record Ask(byte Probe = ProbeVersion) : Message(Kind.Ask);

    /// <summary>
    /// What a server says of itself to anybody who asks: what the welcome that carries a cookie
    /// says, without the cookie, since nobody who asks this is joining.
    /// </summary>
    /// <param name="Speaks">
    /// The <see cref="Version"/> of the server that said it, which is the stamp on the datagram and
    /// so is not written a second time. The one thing here a reader of another version needs: the
    /// rest is a row of a list, and this is whether the row can be joined.
    /// </param>
    /// <param name="LinkId">
    /// As on a <see cref="Welcome"/>. The last field, and so absent from a server that was built
    /// before it, which a reader takes as not said.
    /// </param>
    /// <param name="Optional">As on a <see cref="Welcome"/>, after <paramref name="LinkId"/>.</param>
    /// <param name="Who">
    /// The names of the players on it, after <paramref name="Optional"/>; null for none said. As
    /// many as fit in an answer to an ask, so fewer than <paramref name="Players"/> on a busy
    /// server, and none from a server that wants a password: who is in a world is told to whoever
    /// could join it.
    /// </param>
    public sealed record Facts(string ServerName, string System, bool HasWorld, string Mods, byte Players, byte MaxPlayers,
                               WelcomeFlags Flags, string KsaBuild, ushort Speaks = Version, string LinkId = "", string Optional = "",
                               string[]? Who = null) : Message(Kind.Facts);

    /// <param name="Rtt">The player's round trip to the server, s, as that player last measured it; negative until it has.</param>
    /// <param name="Can">The speed that player's game is managing, as a multiple of real time:
    /// what the room's own speed is held to, and whose name is on it.</param>
    /// <param name="Discord">Whether the server has checked a Discord login for this player. Not
    /// who they are on Discord, which is theirs to tell the room or not.</param>
    /// <param name="Watching">The craft that player's camera is on, as their game says on a <see cref="Ping"/>:
    /// how a player sees who is spectating them, and whom they can give their craft to.</param>
    /// <param name="Editing">Whether that player is in the vehicle editor, as their game says on a
    /// <see cref="Ping"/>: on a new vehicle they fly nothing, so no craft of theirs can say it.</param>
    public readonly record struct Player(byte Id, string Name, bool Loaded, string Controlling, float Rtt, float Can, bool Discord = false, string Watching = "",
                                         bool Editing = false);

    public sealed record Roster(Player[] Players) : Message(Kind.Roster);

    /// <param name="Session">The session's word from its <see cref="Welcome"/>, where it had one.</param>
    public sealed record Bye(string Why, string Session = "") : Message(Kind.Bye);

    /// <param name="Rtt">The round trip this game last measured, s, so the server can tell every player what every other player's is. Negative until it has one.</param>
    /// <param name="Late">How far behind the server's time this game's world is, s, as it last measured.</param>
    /// <param name="Can">The speed this game is managing to run its world at, as a multiple of real
    /// time. The server never warps the world past the slowest of these: a warp nobody can follow is
    /// a warp that leaves somebody behind, and no amount of catching up afterwards is worth that.</param>
    /// <param name="Here">Whether this game's window has the player's attention. An unfocused window is
    /// throttled by Windows, so what it manages says nothing about the machine: it is an absent
    /// player, not a slow one, and the world does not slow down for somebody who is not looking.</param>
    /// <param name="Watching">The craft this game's camera is on, which need not be the one it flies:
    /// a craft its owner is neither in nor looking at is one they have walked away from, and after a
    /// while it goes back to being anybody's.</param>
    /// <param name="Editing">Whether this game is in the vehicle editor, whatever it flies.</param>
    public sealed record Ping(double Sent, float Rtt, float Late, float Can, bool Here, string Watching, bool Editing = false) : Message(Kind.Ping);

    /// <summary>
    /// Nothing but "this game is still here", sent from a thread of its own so a frame loop that has
    /// stopped does not read as a player who has left.
    ///
    /// <para>Empty on purpose. A <see cref="Ping"/> carries the clock, the round trip and what is
    /// being flown, all of it worked out on the game's own thread: sending one from somewhere else
    /// would hand the server a measurement that was never taken, and be answered with a
    /// <see cref="Pong"/> whose timings mean nothing. This says the one thing that is still true
    /// while a game is stalled, and the server reads it for that and nothing else.</para>
    /// </summary>
    public sealed record Alive() : Message(Kind.Alive);

    /// <param name="Echo">The ping's own time, on the asker's clock.</param>
    /// <param name="Answered">When it was answered, on the answerer's clock.</param>
    public sealed record Pong(double Echo, double Answered) : Message(Kind.Pong);

    /// <param name="Universe">The server's universe time, s.</param>
    /// <param name="Sent">When it was that, on the server's own clock, s.</param>
    /// <param name="Speed">How fast universe time runs there: 1, or 0 while it is held.</param>
    /// <param name="Rules">
    /// Which of KSA's rules this world is played by. On the clock because it is said five times a
    /// second to everybody and wants nothing more: a rule the operator changes is every game's
    /// within the second, and a datagram lost costs nothing.
    /// </param>
    public sealed record Clock(double Universe, double Sent, float Speed, WorldRules Rules = WorldRules.All) : Message(Kind.Clock);

    /// <summary>The rules of KSA's that a server decides for everybody in its world.</summary>
    [Flags]
    public enum WorldRules : byte
    {
        None = 0,

        /// <summary>Kittens need food, water and air.</summary>
        LifeSupport = 1,

        /// <summary>Kittens take a dose from radiation.</summary>
        Radiation = 2,

        /// <summary>
        /// Debris left on a launchpad for five minutes is cleared, and a craft nobody has flown or
        /// been near for as long when its site is full: a site whose every pad is taken refuses
        /// every launch from it, and a room full of spent stages was a room in which nobody could
        /// launch at all.
        /// </summary>
        ClearPads = 4,

        All = LifeSupport | Radiation | ClearPads,
    }

    public sealed record Chunk(uint Transfer, ushort Index, ushort Count, byte[] Data) : Message(Kind.Chunk);

    public sealed record Need(uint Transfer, ushort[] Missing) : Message(Kind.Need);

    public sealed record Got(uint Transfer) : Message(Kind.Got);

    /// <param name="Universe">The universe time the world it loaded was at, which starts a server's clock that has none.</param>
    public sealed record Loaded(double Universe) : Message(Kind.Loaded);

    [Flags]
    public enum StateFlags : byte
    {
        None = 0,

        /// <summary>On rails on its owner's game: its orbit says where it is, and nothing need pull it.</summary>
        Rails = 1,

        /// <summary>Touching the ground or the sea, where an orbit says nothing useful.</summary>
        Landed = 2,

        /// <summary>Its engine is lit, so a puppet of it burns rather than coasting silently.</summary>
        EngineOn = 4,
        Lights = 8,

        /// <summary>The craft its owner is flying, sent often; any other it owns is sent seldom.</summary>
        Controlled = 16,

        /// <summary>
        /// Within its owner's physics, said of a craft held only for being there: what keeps the
        /// hold, and what gives the craft up when it is no longer said.
        /// </summary>
        Near = 32,

        /// <summary>
        /// The craft its owner flew into the vehicle editor, which they are in now: held still
        /// against the ground under it if it was in the air, and let go of at the speed it had once
        /// they come out.
        /// </summary>
        Editing = 64,
    }

    /// <summary>
    /// A craft where it is: in its parent body's fixed frame, which a craft on the ground is still in,
    /// and in its inertial frame, which an orbit is set from.
    /// </summary>
    /// <param name="Universe">The universe time it was there.</param>
    /// <param name="Body2Ccf">Its attitude in the body's fixed frame.</param>
    /// <param name="Spin">Its angular velocity in its own frame, rad/s.</param>
    /// <param name="Parts">
    /// How many parts it has, or 0 where that is not said. Where a craft is, is where its centre
    /// is, and a craft that sheds a stage or docks has its centre somewhere else from that moment:
    /// a copy still in the old shape that is put where the new one stands is put metres out.
    /// </param>
    /// <param name="Thrusters">
    /// Which of its RCS thrusters are firing, a bit each in the order the craft's own nozzles come
    /// in, which every game building it from one definition shares; empty when none is. Up to
    /// <see cref="MostThrusterBytes"/> bytes, so a craft with more thrusters than that shows only
    /// its first ones firing.
    /// </param>
    /// <param name="Engines">
    /// Which of its engines' nozzles are firing, the same way, counting every nozzle that is not an
    /// RCS thruster. Which engines burn is the owner's staging, and a copy's own staging is whatever
    /// its definition said when it was sent, so only this says which to draw.
    /// </param>
    /// <param name="DeltaV">
    /// What its owner's game makes of its Δv, m/s, NaN where that is not said. With
    /// <see cref="Propellant"/> and <see cref="ThrustWeight"/> it is what a spectator is shown of the
    /// craft: a copy never burns, so its own tanks, Δv and thrust are not its owner's.
    /// </param>
    /// <param name="Propellant">What its tanks hold in its owner's game, kg, NaN where that is not said.</param>
    /// <param name="ThrustWeight">Its thrust over its weight at its parent body's surface, in its owner's game, NaN where that is not said.</param>
    public sealed record State(byte Owner, string Key, uint Sequence, double Universe, string Body,
                               Vec3 PositionCcf, Vec3 VelocityCcf, Vec3 PositionCci, Vec3 VelocityCci,
                               Quat Body2Ccf, Vec3 Spin, float Throttle, StateFlags Flags, ushort Parts = 0,
                               byte[]? Thrusters = null, byte[]? Engines = null,
                               float DeltaV = float.NaN, float Propellant = float.NaN, float ThrustWeight = float.NaN) : Message(Kind.State);

    /// <summary>The most bytes of thrusters, or of engines, a <see cref="State"/> says, which is 256 of each.</summary>
    public const int MostThrusterBytes = 32;

    /// <param name="Controlling">Whether the player is flying it now, which nobody may take it from; otherwise only kept, as debris it dropped.</param>
    /// <param name="Made">
    /// Whether this game made the craft rather than finding it in the world everyone loaded. Two games
    /// that each send a kitten out of the same capsule call it what KSA calls it and so make one name
    /// for two craft; the server can only tell that apart from two players reaching for one shared
    /// craft because the game says which it is.
    /// </param>
    /// <param name="Near">
    /// Whether the craft is asked for only because it is within this game's physics. A craft
    /// nobody owns is stepped by every game near it, each in its own way, and is in as many places
    /// as there are games: held by one, it is in one. Such a hold is given up to whoever asks to
    /// fly the craft, and lapses when its holder stops saying the craft is near.
    /// </param>
    /// <param name="Undocked">
    /// Whether the game made it by undocking it at a port. KSA gives the half that comes away its old
    /// name back, and gives a freed name to the next piece shed in a crash as well, so the server
    /// cannot tell the two apart by the name: taking every craft made under a docked name for an
    /// undocking, its log said a player undocked a module that had broken off in a crash.
    /// </param>
    public sealed record Claim(string Key, bool Controlling, bool Made, bool Near = false, bool Undocked = false) : Message(Kind.Claim);

    /// <summary>A craft of this game's whose name another player already had, and what it is called from now on.</summary>
    public sealed record Rename(string Was, string Now) : Message(Kind.Rename);

    /// <summary>
    /// A game asking for the shared world to run at this speed, 0 being a pause. One world has one
    /// time, so this is a request put to everyone else rather than a thing a game may simply do.
    /// </summary>
    public sealed record WarpAsk(float Speed) : Message(Kind.WarpAsk);

    /// <summary>A game's answer to what somebody asked for.</summary>
    public sealed record WarpVote(bool Yes) : Message(Kind.WarpVote);

    /// <summary>
    /// KSA would have dropped this game out of warp for a craft of its own, and why, in KSA's own
    /// words. One world has one time, so it is the server's to stop the room's warp or not.
    /// </summary>
    public sealed record WarpStop(WarpStopFor For, string Why) : Message(Kind.WarpStop);

    /// <param name="Who">Whose warp it is: who asked, and who alone may change or stop it.</param>
    /// <param name="Waiting">Players yet to answer, while asking. Empty otherwise.</param>
    public sealed record Warp(byte Who, float Speed, WarpPhase Phase, byte[] Waiting) : Message(Kind.Warp);

    /// <param name="Near">Whether it is held only for being within its holder's physics, and is anybody's to fly.</param>
    public readonly record struct Owner(string Key, byte Id, bool Near = false);

    /// <summary>Who owns which craft, a page at a time: an owner of zero lets a craft go.</summary>
    public sealed record Owners(ushort Page, ushort Pages, Owner[] Entries) : Message(Kind.Owners);

    /// <summary>A craft its owner's game no longer has: destroyed, recovered or boarded.</summary>
    public sealed record Gone(string Key) : Message(Kind.Gone);

    /// <summary>
    /// What another mod says of a craft its player owns, as that craft is now: a car's steering and
    /// throttle, say. The newest word is the only one that matters, so it is said like a state --
    /// often, once, and not again if it is lost.
    ///
    /// <para>Neither this protocol nor the server knows what is in it. <paramref name="Channel"/> is
    /// the mod's own name for what it is saying and carries its version, and
    /// <paramref name="Data"/> is that mod's to read; a game without the mod hears it and nobody
    /// is listening. Relayed as a state is: from the craft's owner, to everybody else.</para>
    /// </summary>
    public sealed record Extra(byte Owner, string Key, string Channel, byte[] Data) : Message(Kind.Extra);

    /// <summary>
    /// Two craft that have docked in one game: <paramref name="Consumed"/> was taken into
    /// <paramref name="Survivor"/>, which is the one craft left.
    ///
    /// <para>From a game, it is that game saying so, of a docking its own craft was in. From the
    /// server, it is the world being told: the craft that is left is <paramref name="By"/>'s,
    /// whoever had it, and the other is no longer in the world, whoever had that. A docking is done
    /// in one world and cannot be done in two, so the game that docks first has the craft and the
    /// other player rides in it.</para>
    /// </summary>
    public sealed record Dock(string Consumed, string Survivor, byte By) : Message(Kind.Dock);

    /// <summary>
    /// The operator sweeping craft out of the world: every craft whose name matches, in every game,
    /// bar the ones being flown.
    ///
    /// <para>A name and not a list, because the server cannot name most of what is out there. It
    /// knows a craft once somebody claims it or says how it is built; the twenty one-part fragments
    /// a spent stage breaks into are claimed by nobody, so a list drawn up here would miss exactly
    /// what the operator is trying to sweep. Each game knows its own world and matches the name
    /// against it.</para>
    ///
    /// <para>Not a <see cref="Gone"/> either: that is one game saying what became of a craft of its
    /// own, and a game that owns the craft is right to ignore it. This is the world being told what
    /// is no longer in it, which is nobody's to disagree with.</para>
    /// </summary>
    /// <param name="Protected">
    /// Which state of the list of craft not to clear this was made against. The list goes by a
    /// transfer and this by a datagram, so a game sweeps only once it holds that state or a later
    /// one: swept first, a craft protected a moment before the sweep would go with the debris.
    /// </param>
    /// <param name="Debris">Whether only debris goes: what KSA itself calls debris, broken off a
    /// craft, and any craft with nothing on it to control it, such as a spent stage. Each game
    /// tells from its own copy of the parts, which every game builds alike, and says gone the
    /// ones it owns, since the server cannot tell debris from a craft by name.</param>
    /// <param name="Spared">
    /// Craft the sweep matches and leaves, by name: those a connected player holds and has flown,
    /// which are their craft and not debris. Null for none.
    /// </param>
    public sealed record Swept(string Like, uint Protected = 0, bool Debris = false, string[]? Spared = null) : Message(Kind.Swept);

    /// <summary>The most craft one <see cref="Swept"/> spares, which is what one datagram holds.</summary>
    public const int MostSparedInASweep = 48;

    /// <summary>
    /// Whether a craft's name matches what the operator swept by: empty or "*" is everything, and
    /// * and ? stand for any run and any one character. Both ends match the same way or they sweep
    /// different craft.
    /// </summary>
    public static bool Matches(string key, string like) =>
        like.Length == 0 || like == "*" || Glob(key.AsSpan(), like.AsSpan());

    /// <summary>Whether what was swept by stands for many craft, rather than naming one.</summary>
    public static bool IsPattern(string like) => like.Length == 0 || like.Contains('*') || like.Contains('?');

    /// <summary>
    /// The craft a name was shed from, nearest first: KSA names a piece that comes off a stack after
    /// the stack it left, so <c>Rocket_2_5</c> came off <c>Rocket_2</c>, which came off
    /// <c>Rocket</c>. A piece whose name is already taken gets a <c>" 2"</c> on the end instead,
    /// which is the same thing said another way.
    ///
    /// <para>This is how a game tells whose debris a craft is. A world holds craft nobody asked for
    /// -- its copy of another player's rocket sheds pieces of its own as the stack is remade under
    /// it -- and distance cannot tell those from the launch this player just made, because both are
    /// next to somebody. The name can: a piece of another player's rocket says so in its own name.</para>
    /// </summary>
    public static IEnumerable<string> ShedFrom(string key)
    {
        // A name is only ever shortened here, so this ends.
        while (true)
        {
            int cut = key.LastIndexOfAny(['_', ' ']);
            if (cut <= 0 || cut == key.Length - 1) yield break;
            foreach (char c in key.AsSpan()[(cut + 1)..]) if (!char.IsAsciiDigit(c)) yield break;
            key = key[..cut];
            yield return key;
        }
    }

    private static bool Glob(ReadOnlySpan<char> text, ReadOnlySpan<char> pattern)
    {
        while (pattern.Length > 0)
        {
            if (pattern[0] == '*')
            {
                pattern = pattern[1..];
                if (pattern.Length == 0) return true;
                for (int i = 0; i <= text.Length; i++) if (Glob(text[i..], pattern)) return true;
                return false;
            }
            if (text.Length == 0) return false;
            if (pattern[0] != '?' && char.ToLowerInvariant(pattern[0]) != char.ToLowerInvariant(text[0])) return false;
            text = text[1..];
            pattern = pattern[1..];
        }
        return text.Length == 0;
    }

    public sealed record Chat(byte From, string Text) : Message(Kind.Chat);

    /// <summary>A console line typed into a game's chat, which the server runs only for an admin.</summary>
    /// <param name="Session">The session's word from its <see cref="Welcome"/>, where it had one.</param>
    public sealed record Command(string Line, string Session = "") : Message(Kind.Command);

    /// <summary>
    /// Something a game saw that only it could see, for the server's log: a touch of two docking
    /// ports that docked nothing happens in one world and is told to nobody, so whoever runs a
    /// server could learn of it only from a log a player thought to send. Sent once and not again
    /// if lost; a server that does not know the kind drops it as it drops any datagram it cannot
    /// read, so a game may say it to a server older than itself.
    /// </summary>
    public sealed record Note(string Text) : Message(Kind.Note);

    /// <summary>
    /// A kitten died in this game, aboard a craft that is not another player's here. Said again
    /// until the <see cref="MemorialList"/> the server sends back has it, since it is the one
    /// moment anybody knows whose game it was.
    /// </summary>
    /// <param name="Cause">KSA's cause of death, by its name in the save: the server knows nothing of KSA.</param>
    /// <param name="Craft">What the kitten was aboard, or its own name on EVA; nothing where this game did not know.</param>
    public sealed record Died(string Kitten, string Cause, string Craft) : Message(Kind.Died);

    /// <summary>
    /// The server is about to stop, and how long it has left: said again every second until it
    /// does, so a game shows the time running out and a player can land before the world goes.
    /// A game that does not know the kind drops it, so a server may say it to games older than
    /// itself; they get the <see cref="Bye"/> all the same.
    /// </summary>
    /// <param name="Why">What the stop is for, said by whoever stopped it.</param>
    /// <param name="Session">The session's word from its <see cref="Welcome"/>, as on a <see cref="Bye"/>: anybody can write the server's address on a datagram.</param>
    public sealed record Closing(float Seconds, string Why, string Session = "") : Message(Kind.Closing);

    /// <summary>
    /// The server asking a game for its logs, this session's as it stands among them. A game sends
    /// them only to the developer's test server, by the address it joined, whatever server asks.
    /// </summary>
    /// <param name="Why">What they are wanted for, said by whoever asked.</param>
    /// <param name="Session">The session's word, as on a <see cref="Closing"/>.</param>
    public sealed record LogsWanted(string Why, string Session = "") : Message(Kind.LogsWanted);

    /// <summary>
    /// A craft handed by the player flying it to a player spectating it. From a game, asking the
    /// server to; from the server, telling the player it went to that it is theirs now, so their
    /// game takes the controls rather than waiting to notice.
    /// </summary>
    /// <param name="Key">The craft.</param>
    /// <param name="Player">From a game, whom it is for; from the server, who gave it.</param>
    /// <param name="Session">The session's word, as on a <see cref="Command"/>: anybody can write the address of a player on a datagram.</param>
    public sealed record Give(string Key, byte Player, string Session = "") : Message(Kind.Give);

    /// <summary>
    /// A craft given another name: asked of the server by a game, with nobody in
    /// <paramref name="By"/>, and said by the server to every game once it has done it, with who
    /// asked. Every record of the craft follows the name, and every game renames its copy.
    /// </summary>
    /// <param name="By">Who renamed it, or 0 for the server's own console.</param>
    /// <param name="Serial">Which rename this is, counted by the server: it says each one more than
    /// once, and a game acts on each once.</param>
    public sealed record Name(string Was, string Now, byte By = 0, uint Serial = 0) : Message(Kind.Name);

    /// <summary>
    /// What a player is on this server, said by the server until the game says the same back. A
    /// game answers a token only once it is written down, so a server that has heard one back
    /// knows the one it replaces can stop working.
    /// </summary>
    /// <param name="Admin">What this player is on this server from now. A game told it is no admin
    /// throws away whatever token it had for that server, so revoking one needs nothing else said.</param>
    /// <param name="Token">A token to keep and offer at the next join, empty when there is nothing new
    /// to keep: an admin who was recognised at the join already has one.</param>
    /// <param name="Role">Which commands this player may run, read from the end of the datagram: a game
    /// of 0.26.0 neither sends nor reads it, and takes <paramref name="Admin"/> as all it says.</param>
    public sealed record Op(bool Admin, string Token, Role Role = Role.Admin) : Message(Kind.Op)
    {
        /// <summary>
        /// Whether a game saying this back is saying back what it was told. Not by the role, which a
        /// game of 0.26.0 drops: compared whole, its answer would never match, and the server would
        /// say the same thing to it twice a second for as long as it stayed.
        /// </summary>
        public bool SaysBack(Op? told) => told is not null && told.Admin == Admin && told.Token == Token;
    }

    /// <summary>What a player may do on a server: each can do everything the one before it can.</summary>
    public enum Role : byte
    {
        Player = 0,

        /// <summary>Keeps the world tidy and running: clears debris, protects, renames, saves and loads, kicks.</summary>
        Trusted = 1,

        /// <summary>Everything, including who else may, and what cannot be put back.</summary>
        Admin = 2,

        /// <summary>An admin who may also read the server's log, which names everybody's comings and goings: given by the discord-operators setting alone.</summary>
        Operator = 3,
    }

    /// <summary>
    /// Who this game's player is on Discord: the certificate the login service signed for this
    /// machine's key, and that key's signature over the nonce of this join and the address the
    /// player typed. Said until a <see cref="DiscordUser"/> answers it.
    /// </summary>
    public sealed record DiscordProof(string Cert, string Aud, string Signature) : Message(Kind.DiscordProof);

    /// <summary>Who the last <see cref="DiscordProof"/> said this player is, or why the server would not take it.</summary>
    /// <param name="Id">The Discord user's id, empty with <paramref name="Refused"/> saying why.</param>
    /// <param name="Name">What Discord shows them as, for the game to say back to the player.</param>
    public sealed record DiscordUser(string Id, string Name, string Refused) : Message(Kind.DiscordUser);

    /// <summary>The server asking a player for a save of its world, to hand players who join after.</summary>
    public sealed record Snapshot(string Why) : Message(Kind.Snapshot);

    /// <param name="Why">Why this game will not hand its world over, said to everyone.</param>
    /// <remarks>A world KSA cannot load is worse than a world an hour old: a game that has one keeps
    /// it to itself and the server asks somebody else.</remarks>
    public sealed record NoWorld(string Why) : Message(Kind.NoWorld);

    public static int Write(Message message, Span<byte> into)
    {
        Writer w = new(into);
        w.Bytes(Mark);
        w.U16(Version);
        w.U8((byte)message.Kind);
        switch (message)
        {
            case Hello h:
                w.Text(h.Name, NameChars);
                w.Text(h.KsaBuild, 64);
                w.LongText(h.Mods, 4000);
                w.Text(h.System, NameChars);
                w.Text(h.Password, 64);
                w.Text(h.Token, TokenChars);
                w.Text(h.Cookie, CookieChars);
                if (h.Sessions) w.U8(1);
                break;
            case Welcome m:
                w.U8(m.Id);
                w.LongText(m.Refused, RefusedChars);
                w.Text(m.ServerName, 64);
                w.U8(m.HasWorld ? (byte)1 : (byte)0);
                w.Text(m.Cookie, CookieChars);
                w.Text(m.System, NameChars);
                w.LongText(m.Mods, ProbeModsChars);
                w.U8(m.Players);
                w.U8(m.MaxPlayers);
                w.U8((byte)m.Flags);
                w.Text(m.KsaBuild, 64);
                w.Text(m.LinkId, IdChars);
                w.Text(m.Discord, KSAMultiplayer.Discord.NonceChars);
                if (m.Session.Length > 0 || m.Optional.Length > 0) w.Text(m.Session, CookieChars);
                if (m.Optional.Length > 0) w.Text(m.Optional, OptionalChars);
                break;
            case Ask a:
                w.U8(a.Probe);
                w.Zeros(AskBytes - w.At);
                break;
            case Facts f:
                w.U8(ProbeVersion);
                w.Text(f.ServerName, 64);
                w.Text(f.System, NameChars);
                w.U8(f.HasWorld ? (byte)1 : (byte)0);
                w.LongText(f.Mods, ProbeModsChars);
                w.U8(f.Players);
                w.U8(f.MaxPlayers);
                w.U8((byte)f.Flags);
                w.Text(f.KsaBuild, 64);
                w.Text(f.LinkId, IdChars);
                w.Text(f.Optional, OptionalChars);
                // Names past what an ask is answered with are left out rather than made room for:
                // the count says how many there are, and a server may have 250.
                int count = w.At;
                w.U8(0);
                byte said = 0;
                foreach (string name in f.Who ?? [])
                {
                    string clipped = name.Length > NameChars ? name[..NameChars] : name;
                    if (said == byte.MaxValue || w.At + 1 + Encoding.UTF8.GetByteCount(clipped) > AskBytes) break;
                    w.Text(clipped, NameChars);
                    said++;
                }
                w.Put(count, said);
                break;
            case Roster r:
                w.U8((byte)Math.Min(r.Players.Length, 64));
                foreach (Player p in r.Players.Take(64))
                {
                    w.U8(p.Id);
                    w.Text(p.Name, NameChars);
                    w.U8((byte)((p.Loaded ? 1 : 0) | (p.Discord ? 2 : 0) | (p.Editing ? 4 : 0)));
                    w.Text(p.Controlling, KeyChars);
                    w.F32(p.Rtt);
                    w.F32(p.Can);
                    w.Text(p.Watching, KeyChars);
                }
                break;
            case Bye b:
                w.Text(b.Why, 200);
                if (b.Session.Length > 0) w.Text(b.Session, CookieChars);
                break;
            case Alive:
                break;
            case Ping p:
                w.F64(p.Sent);
                w.F32(p.Rtt);
                w.F32(p.Late);
                w.F32(p.Can);
                w.U8(p.Here ? (byte)1 : (byte)0);
                w.Text(p.Watching, KeyChars);
                w.U8(p.Editing ? (byte)1 : (byte)0);
                break;
            case Pong p:
                w.F64(p.Echo);
                w.F64(p.Answered);
                break;
            case Clock c:
                w.F64(c.Universe);
                w.F64(c.Sent);
                w.F32(c.Speed);
                w.U8((byte)c.Rules);
                break;
            case Chunk c:
                w.U32(c.Transfer);
                w.U16(c.Index);
                w.U16(c.Count);
                w.U16((ushort)c.Data.Length);
                w.Bytes(c.Data);
                break;
            case Need n:
                w.U32(n.Transfer);
                w.U16((ushort)Math.Min(n.Missing.Length, MostNeeded));
                foreach (ushort i in n.Missing.Take(MostNeeded)) w.U16(i);
                break;
            case Got g:
                w.U32(g.Transfer);
                break;
            case Loaded l:
                w.F64(l.Universe);
                break;
            case State s:
                w.U8(s.Owner);
                w.Text(s.Key, KeyChars);
                w.U32(s.Sequence);
                w.F64(s.Universe);
                w.Text(s.Body, 64);
                w.V3d(s.PositionCcf);
                w.V3f(s.VelocityCcf);
                w.V3d(s.PositionCci);
                w.V3f(s.VelocityCci);
                w.F32((float)s.Body2Ccf.X);
                w.F32((float)s.Body2Ccf.Y);
                w.F32((float)s.Body2Ccf.Z);
                w.F32((float)s.Body2Ccf.W);
                w.V3f(s.Spin);
                w.F32(s.Throttle);
                w.U8((byte)s.Flags);
                w.U16(s.Parts);
                WriteNozzles(ref w, s.Thrusters);
                WriteNozzles(ref w, s.Engines);
                w.F32(s.DeltaV);
                w.F32(s.Propellant);
                w.F32(s.ThrustWeight);
                break;
            case Claim c:
                w.Text(c.Key, KeyChars);
                w.U8(c.Controlling ? (byte)1 : (byte)0);
                w.U8(c.Made ? (byte)1 : (byte)0);
                w.U8(c.Near ? (byte)1 : (byte)0);
                w.U8(c.Undocked ? (byte)1 : (byte)0);
                break;
            case Rename n:
                w.Text(n.Was, KeyChars);
                w.Text(n.Now, KeyChars);
                break;
            case WarpAsk a:
                w.F32(a.Speed);
                break;
            case WarpVote v:
                w.U8(v.Yes ? (byte)1 : (byte)0);
                break;
            case WarpStop stop:
                w.U8((byte)stop.For);
                w.Text(stop.Why, ChatChars);
                break;
            case Warp warp:
                w.U8(warp.Who);
                w.F32(warp.Speed);
                w.U8((byte)warp.Phase);
                w.U8((byte)Math.Min(warp.Waiting.Length, 64));
                foreach (byte id in warp.Waiting.Take(64)) w.U8(id);
                break;
            case Owners o:
                w.U16(o.Page);
                w.U16(o.Pages);
                w.U8((byte)Math.Min(o.Entries.Length, OwnersPerPage));
                foreach (Owner e in o.Entries.Take(OwnersPerPage))
                {
                    w.Text(e.Key, KeyChars);
                    w.U8(e.Id);
                    w.U8(e.Near ? (byte)1 : (byte)0);
                }
                break;
            case Gone g:
                w.Text(g.Key, KeyChars);
                break;
            case Extra x:
                w.U8(x.Owner);
                w.Text(x.Key, KeyChars);
                w.Text(x.Channel, ChannelChars);
                w.U8((byte)Math.Min(x.Data.Length, ExtraBytes));
                w.Bytes(x.Data.AsSpan(0, Math.Min(x.Data.Length, ExtraBytes)));
                break;
            case Dock d:
                w.Text(d.Consumed, KeyChars);
                w.Text(d.Survivor, KeyChars);
                w.U8(d.By);
                break;
            case Swept s2:
                w.Text(s2.Like, KeyChars);
                w.U32(s2.Protected);
                w.U8((byte)(s2.Debris ? 1 : 0));
                string[] spared = s2.Spared ?? [];
                w.U8((byte)Math.Min(spared.Length, MostSparedInASweep));
                foreach (string name in spared.Take(MostSparedInASweep)) w.Text(name, KeyChars);
                break;
            case Chat c:
                w.U8(c.From);
                w.Text(c.Text, ChatChars);
                break;
            case Command c2:
                w.Text(c2.Line, ChatChars);
                if (c2.Session.Length > 0) w.Text(c2.Session, CookieChars);
                break;
            case Note n2:
                w.LongText(n2.Text, NoteChars);
                break;
            case Died dd:
                w.Text(dd.Kitten, KeyChars);
                w.Text(dd.Cause, MemorialList.CauseChars);
                w.Text(dd.Craft, KeyChars);
                break;
            case Closing cl:
                w.F32(cl.Seconds);
                w.Text(cl.Why, 200);
                w.Text(cl.Session, CookieChars);
                break;
            case LogsWanted lw:
                w.Text(lw.Why, 200);
                w.Text(lw.Session, CookieChars);
                break;
            case Give g:
                w.Text(g.Key, KeyChars);
                w.U8(g.Player);
                w.Text(g.Session, CookieChars);
                break;
            case Name nm:
                w.Text(nm.Was, KeyChars);
                w.Text(nm.Now, KeyChars);
                w.U8(nm.By);
                w.U32(nm.Serial);
                break;
            case Op o:
                w.U8(o.Admin ? (byte)1 : (byte)0);
                w.Text(o.Token, TokenChars);
                w.U8((byte)o.Role);
                break;
            case DiscordProof dp:
                w.LongText(dp.Cert, KSAMultiplayer.Discord.CertChars);
                w.Text(dp.Aud, 255);
                w.Text(dp.Signature, KSAMultiplayer.Discord.SignatureChars);
                break;
            case DiscordUser du:
                w.Text(du.Id, KSAMultiplayer.Discord.IdChars);
                w.Text(du.Name, NameChars * 2);
                w.Text(du.Refused, 200);
                break;
            case Snapshot s:
                w.Text(s.Why, 200);
                break;
            case NoWorld n:
                w.Text(n.Why, 200);
                break;
        }
        return w.At;
    }

    /// <summary>
    /// A datagram read, or null for one that is not ours, is of another version, or is cut short:
    /// <paramref name="version"/> says which version it was, for a refusal to name.
    ///
    /// <para>An <see cref="Ask"/> and a <see cref="Facts"/> are read whatever that version is.</para>
    /// </summary>
    public static Message? Read(ReadOnlySpan<byte> data, out ushort version)
    {
        version = 0;
        if (data.Length < 7 || !data[..4].SequenceEqual(Mark)) return null;
        version = BinaryPrimitives.ReadUInt16LittleEndian(data[4..]);
        Reader r = new(data[7..]);
        try
        {
            switch ((Kind)data[6])
            {
                // Whatever it says of itself: the asker only needs answering, in the one form this
                // can write.
                case Kind.Ask:
                    return new Ask(r.U8());
                case Kind.Facts:
                    // A form this cannot read is a server that answered and no more than that,
                    // which is what a datagram of another version already is to whoever asked.
                    if (r.U8() != ProbeVersion) return null;
                    return new Facts(r.Text(64), r.Text(NameChars), r.U8() != 0, r.LongText(ProbeModsChars), r.U8(), r.U8(), (WelcomeFlags)r.U8(), r.Text(64), version,
                                     r.More ? r.Text(IdChars) : "", r.More ? r.Text(OptionalChars) : "", r.More ? Names(ref r) : null);
            }
            if (version != Version) return null;
            Message m = (Kind)data[6] switch
            {
                Kind.Hello => new Hello(r.Text(NameChars), r.Text(64), r.LongText(4000), r.Text(NameChars), r.Text(64), r.Text(TokenChars), r.Text(CookieChars), r.More && r.U8() != 0),
                Kind.Welcome => new Welcome(r.U8(), r.LongText(RefusedChars), r.Text(64), r.U8() != 0, r.Text(CookieChars), r.Text(NameChars), r.LongText(ProbeModsChars),
                                            r.U8(), r.U8(), (WelcomeFlags)r.U8(), r.Text(64), r.Text(IdChars), r.Text(KSAMultiplayer.Discord.NonceChars), r.More ? r.Text(CookieChars) : "",
                                            r.More ? r.Text(OptionalChars) : ""),
                Kind.Roster => ReadRoster(ref r),
                Kind.Bye => new Bye(r.Text(200), r.More ? r.Text(CookieChars) : ""),
                Kind.Alive => new Alive(),
                Kind.Ping => new Ping(r.F64(), r.F32(), r.F32(), r.F32(), r.U8() != 0, r.Text(KeyChars), r.U8() != 0),
                Kind.Pong => new Pong(r.F64(), r.F64()),
                Kind.Clock => new Clock(r.F64(), r.F64(), r.F32(), (WorldRules)r.U8() & WorldRules.All),
                Kind.Chunk => new Chunk(r.U32(), r.U16(), r.U16(), r.Take(r.U16()).ToArray()),
                Kind.Need => ReadNeed(ref r),
                Kind.Got => new Got(r.U32()),
                Kind.Loaded => new Loaded(r.F64()),
                Kind.State => new State(r.U8(), r.Text(KeyChars), r.U32(), r.F64(), r.Text(64), r.V3d(), r.V3f(), r.V3d(), r.V3f(),
                                        new Quat(r.F32(), r.F32(), r.F32(), r.F32()).Normalized(), r.V3f(), r.F32(), (StateFlags)r.U8(), r.U16(),
                                        ReadNozzles(ref r), ReadNozzles(ref r), r.F32(), r.F32(), r.F32()),
                Kind.Claim => new Claim(r.Text(KeyChars), r.U8() != 0, r.U8() != 0, r.U8() != 0, r.U8() != 0),
                Kind.Rename => new Rename(r.Text(KeyChars), r.Text(KeyChars)),
                Kind.WarpAsk => new WarpAsk(r.F32()),
                Kind.WarpVote => new WarpVote(r.U8() != 0),
                Kind.WarpStop => new WarpStop((WarpStopFor)r.U8(), r.Text(ChatChars)),
                Kind.Warp => ReadWarp(ref r),
                Kind.Owners => ReadOwners(ref r),
                Kind.Gone => new Gone(r.Text(KeyChars)),
                Kind.Dock => new Dock(r.Text(KeyChars), r.Text(KeyChars), r.U8()),
                Kind.Extra => new Extra(r.U8(), r.Text(KeyChars), r.Text(ChannelChars), r.Take(Math.Min((int)r.U8(), ExtraBytes)).ToArray()),
                Kind.Swept => ReadSwept(ref r),
                Kind.Chat => new Chat(r.U8(), r.Text(ChatChars)),
                Kind.Command => new Command(r.Text(ChatChars), r.More ? r.Text(CookieChars) : ""),
                Kind.Note => new Note(r.LongText(NoteChars)),
                Kind.Died => new Died(r.Text(KeyChars), r.Text(MemorialList.CauseChars), r.Text(KeyChars)),
                Kind.Closing => new Closing(r.F32(), r.Text(200), r.Text(CookieChars)),
                Kind.LogsWanted => new LogsWanted(r.Text(200), r.Text(CookieChars)),
                Kind.Give => new Give(r.Text(KeyChars), r.U8(), r.Text(CookieChars)),
                Kind.Name => new Name(r.Text(KeyChars), r.Text(KeyChars), r.U8(), r.U32()),
                Kind.Op => ReadOp(ref r),
                Kind.DiscordProof => new DiscordProof(r.LongText(KSAMultiplayer.Discord.CertChars), r.Text(255), r.Text(KSAMultiplayer.Discord.SignatureChars)),
                Kind.DiscordUser => new DiscordUser(r.Text(KSAMultiplayer.Discord.IdChars), r.Text(NameChars * 2), r.Text(200)),
                Kind.Snapshot => new Snapshot(r.Text(200)),
            Kind.NoWorld => new NoWorld(r.Text(200)),
                _ => throw new FormatException(),
            };
            return m is State s && !Finite(s) ? null : m;
        }
        catch (Exception e) when (e is ArgumentOutOfRangeException or FormatException or DecoderFallbackException)
        {
            return null;
        }
    }

    // A state with anything not a number in it would put a craft nowhere.
    private static bool Finite(State s) =>
        double.IsFinite(s.Universe) && s.PositionCcf.IsFinite && s.VelocityCcf.IsFinite && s.PositionCci.IsFinite && s.VelocityCci.IsFinite
        && s.Body2Ccf.IsFinite && s.Spin.IsFinite && float.IsFinite(s.Throttle) && s.Key.Length > 0;

    private static Warp ReadWarp(ref Reader r)
    {
        byte who = r.U8();
        float speed = r.F32();
        WarpPhase phase = (WarpPhase)r.U8();
        byte[] waiting = new byte[Math.Min((int)r.U8(), 64)];
        for (int i = 0; i < waiting.Length; i++) waiting[i] = r.U8();
        return new Warp(who, speed, phase, waiting);
    }

    private static Op ReadOp(ref Reader r)
    {
        bool admin = r.U8() != 0;
        string token = r.Text(TokenChars);
        // Absent from a game of 0.26.0, which knew only admins.
        Role role = r.More ? (Role)Math.Min(r.U8(), (byte)Role.Operator) : admin ? Role.Admin : Role.Player;
        return new Op(admin, token, role);
    }

    private static void WriteNozzles(ref Writer w, byte[]? firing)
    {
        ReadOnlySpan<byte> said = firing is { } f ? f.AsSpan(0, Math.Min(f.Length, MostThrusterBytes)) : [];
        w.U8((byte)said.Length);
        w.Bytes(said);
    }

    private static byte[]? ReadNozzles(ref Reader r)
    {
        int n = Math.Min((int)r.U8(), MostThrusterBytes);
        return n == 0 ? null : r.Take(n).ToArray();
    }

    private static string[]? Names(ref Reader r)
    {
        string[] names = new string[r.U8()];
        for (int i = 0; i < names.Length; i++) names[i] = r.Text(NameChars);
        return names.Length == 0 ? null : names;
    }

    private static Roster ReadRoster(ref Reader r)
    {
        Player[] players = new Player[r.U8()];
        for (int i = 0; i < players.Length; i++)
        {
            byte id = r.U8();
            string name = r.Text(NameChars);
            byte flags = r.U8();
            players[i] = new Player(id, name, (flags & 1) != 0, r.Text(KeyChars), r.F32(), r.F32(), (flags & 2) != 0, r.Text(KeyChars), (flags & 4) != 0);
        }
        return new Roster(players);
    }

    private static Need ReadNeed(ref Reader r)
    {
        uint transfer = r.U32();
        ushort[] missing = new ushort[Math.Min((int)r.U16(), MostNeeded)];
        for (int i = 0; i < missing.Length; i++) missing[i] = r.U16();
        return new Need(transfer, missing);
    }

    private static Swept ReadSwept(ref Reader r)
    {
        string like = r.Text(KeyChars);
        uint serial = r.U32();
        bool debris = r.U8() != 0;
        string[] spared = new string[Math.Min((int)r.U8(), MostSparedInASweep)];
        for (int i = 0; i < spared.Length; i++) spared[i] = r.Text(KeyChars);
        return new Swept(like, serial, debris, spared.Length > 0 ? spared : null);
    }

    private static Owners ReadOwners(ref Reader r)
    {
        ushort page = r.U16(), pages = r.U16();
        Owner[] entries = new Owner[Math.Min((int)r.U8(), OwnersPerPage)];
        for (int i = 0; i < entries.Length; i++) entries[i] = new Owner(r.Text(KeyChars), r.U8(), r.U8() != 0);
        return new Owners(page, pages, entries);
    }

    /// <summary>
    /// A player's name: <see cref="Clip"/>, and without the characters that are not seen, which let
    /// two names look the same and one run backwards.
    /// </summary>
    public static string PlayerName(string? s) =>
        Clip(new string((s ?? "").Where(c => char.GetUnicodeCategory(c) is not (System.Globalization.UnicodeCategory.Format
            or System.Globalization.UnicodeCategory.LineSeparator or System.Globalization.UnicodeCategory.ParagraphSeparator)).ToArray()), NameChars);

    /// <summary>A name or text cut to so many characters, trimmed, with control characters taken out.</summary>
    public static string Clip(string? s, int chars)
    {
        string t = new((s ?? "").Where(c => !char.IsControl(c)).ToArray());
        t = t.Trim();
        if (t.Length <= chars) return t;
        // Never through the middle of a character made of two: half an emoji is no character, and
        // is drawn and sent as a replacement mark.
        int cut = chars > 0 && char.IsHighSurrogate(t[chars - 1]) ? chars - 1 : chars;
        return t[..cut];
    }

    private ref struct Writer(Span<byte> into)
    {
        private readonly Span<byte> _into = into;
        public int At { get; private set; }

        public void Bytes(ReadOnlySpan<byte> b)
        {
            b.CopyTo(_into[At..]);
            At += b.Length;
        }

        public void U8(byte v) => _into[At++] = v;

        /// <summary>A byte written over one already written, for a count known only after what it counts.</summary>
        public readonly void Put(int at, byte v) => _into[at] = v;

        // Cleared rather than skipped: the buffer is the sender's own and holds its last datagram.
        public void Zeros(int n)
        {
            _into.Slice(At, n).Clear();
            At += n;
        }

        public void U16(ushort v)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(_into[At..], v);
            At += 2;
        }

        public void U32(uint v)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(_into[At..], v);
            At += 4;
        }

        public void F32(float v)
        {
            BinaryPrimitives.WriteSingleLittleEndian(_into[At..], v);
            At += 4;
        }

        public void F64(double v)
        {
            BinaryPrimitives.WriteDoubleLittleEndian(_into[At..], v);
            At += 8;
        }

        // Doubles for a position: a float is a metre out at 16,000 km from a body's centre.
        public void V3d(Vec3 v)
        {
            F64(v.X);
            F64(v.Y);
            F64(v.Z);
        }

        public void V3f(Vec3 v)
        {
            F32((float)v.X);
            F32((float)v.Y);
            F32((float)v.Z);
        }

        public void LongText(string? s, int chars)
        {
            s ??= "";
            if (s.Length > chars) s = s[..chars];
            U16((ushort)Encoding.UTF8.GetByteCount(s));
            At += Encoding.UTF8.GetBytes(s, _into[At..]);
        }

        // A length byte and UTF-8, cut to so many characters and never mid-character.
        public void Text(string? s, int chars)
        {
            s ??= "";
            if (s.Length > chars) s = s[..chars];
            int n = Encoding.UTF8.GetByteCount(s);
            while (n > 255)
            {
                s = s[..^1];
                n = Encoding.UTF8.GetByteCount(s);
            }
            U8((byte)n);
            At += Encoding.UTF8.GetBytes(s, _into[At..]);
        }
    }

    private ref struct Reader(ReadOnlySpan<byte> from)
    {
        private readonly ReadOnlySpan<byte> _from = from;
        private int _at;

        /// <summary>Whether anything is left to read: what a field added at the end of a datagram is asked for by.</summary>
        public readonly bool More => _at < _from.Length;

        public ReadOnlySpan<byte> Take(int n)
        {
            if (_at + n > _from.Length) throw new ArgumentOutOfRangeException(nameof(n));
            ReadOnlySpan<byte> b = _from.Slice(_at, n);
            _at += n;
            return b;
        }

        public byte U8() => Take(1)[0];
        public ushort U16() => BinaryPrimitives.ReadUInt16LittleEndian(Take(2));
        public uint U32() => BinaryPrimitives.ReadUInt32LittleEndian(Take(4));
        public float F32() => BinaryPrimitives.ReadSingleLittleEndian(Take(4));
        public double F64() => BinaryPrimitives.ReadDoubleLittleEndian(Take(8));
        public Vec3 V3d() => new(F64(), F64(), F64());
        public Vec3 V3f() => new(F32(), F32(), F32());

        public string LongText(int chars)
        {
            string s = Encoding.UTF8.GetString(Take(U16()));
            return s.Length > chars ? s[..chars] : s;
        }

        public string Text(int chars)
        {
            string s = Encoding.UTF8.GetString(Take(U8()));
            return s.Length > chars ? s[..chars] : s;
        }
    }
}
