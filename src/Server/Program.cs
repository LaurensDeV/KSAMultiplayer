using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using KSAMultiplayer;
using KSAMultiplayer.Server;

const string Usage = """
    ksamp-server: a dedicated server for KSA Multiplayer.

    Usage: ksamp-server [options]

      --port <n>             UDP port to listen on (default 28500)
      --bind <address>       address to listen on (default every address)
      --name <text>          the server's name, shown to players
      --password <text>      a password players must give (default none)
      --max-players <n>      the most players at once (default 16)
      --max-craft <n>        the most craft one player holds at once (default 2048)
      --data <dir>           where the world is kept between runs (default ./data)
      --world <path>         start from this KSA save: its folder, or a zip of it,
                             replacing any world kept in --data
      --ksa-build <build>    the KSA build players must run (default: the one
                             this server was built for)
      --mods <a,b,c>         the mods players must have (default: those of whoever
                             gave the server its world, which follows whoever last
                             handed one over)
      --snapshot-every <s>   seconds between fresh saves of the world (default 300)
      --warp-answer <s>      seconds everyone has to answer a warp (default 30)
      --most-warp <x>        the fastest warp a player may ask for (default 100000)
      --keep-time            let universe time run with nobody playing
      --life-support <bool>  whether kittens need food, water and air, for every player
                             (default true)
      --radiation <bool>     whether kittens take a dose from radiation, for every player
                             (default true)
      --speed <x>            how fast universe time runs (default 1)
      --lapse-within <s>     seconds a craft stays its owner's while they are not near it (default 10)
      --kept-away <s>        seconds a player's craft are kept for them after they leave (default 120)
      --advertise            list this server in the public directories so players can find it.
                             Off by default: being listed publishes the address this server is
                             reached at, which is a decision for whoever runs the machine
      --advertise-as <host>  the hostname to be listed under (default: the address a directory
                             sees the announcement arrive from)
      --directories <urls>   where to announce, separated by commas (default: the built-in list)
      --config <path>        the settings file (default: ksamp-server.toml beside the server)
      --trace <path>         write the clock, the warp and how late each player says they are to
                             this file, a line of JSON at a time, for a test that samples a room
                             through a warp. A flag only, and no setting
      --help                 this

    Or, instead of serving anything, stand between the games and a real server and hold their
    datagrams back, for testing this protocol over a wire that is not loopback:

      --relay <host:port>    the server to pass everything to. The games are pointed at this
                             process instead, and it serves no world of its own
      --latency <ms>         how long each datagram is held, each way (default 25). The round
                             trip a game sees is twice this, and so is the path to another game
      --jitter <ms>          how much that varies, give or take (default 0). This is also what
                             makes datagrams pass each other, so reordering is not a setting
                             of its own: it is what a delay that varies already means
      --drop <share>         the share of datagrams thrown away, 0 to 1 (default 0)

    Every option but --config and --trace can also be given as an environment variable -- KSAMP_PORT,
    KSAMP_NAME, KSAMP_PASSWORD and so on, the option's name in capitals with dashes as
    underscores -- and every one but --world, --config and --trace as a line in the settings file:
    port = 28500. A flag wins over the environment, and the environment over the file. With no
    file, the server writes one with every setting at its default.

    A variable set here overrides the file for good, so the console cannot change what it gives:
    use one for a setting that belongs to the machine, and the file for the rest.

    With no world, the first player to join gives the server theirs -- or set empty-world to a
    system and the server starts with an empty world of its own instead.

    Console commands, on standard input: players, say <text>, kick <name> [why],
    op <name>, deop <name>, admins, clear [name], protect <craft>, unprotect <craft>, protected,
    reload, save [name], saves, load <name>, delete <name>, fresh, status, version, help, quit,
    settings, set <key> <value>.

    An admin can type those same commands into a game's chat with a / in front. op hands the player
    a token their game keeps and offers at every join after, so they stay an admin without a
    password to type or to lose; deop takes it back, from a name whether or not it is playing. The
    list is admins.json beside the world, and holds only each token's hash.

    op discord:<user id> makes a Discord user an admin from whichever machine they log in on: they
    press Log in with Discord in the Multiplayer window, and the login service in discord-login
    vouches for who they are. op <name> on a player who has logged in does the same, and deop
    discord:<user id> takes it back. Until a Discord user is an admin, nothing asks the service.

    quit, settings
    and set are the console's alone: a server nobody can start again, or one whose password an
    admin has changed, is not something to hand out by accident.

    fresh throws the world away and puts an empty one in its place, the one empty-world names:
    every craft gone, universe time started over, and everybody handed the new world where they
    stand. The world it throws away is kept first as a 'before fresh' save, which load brings back;
    an admin may run it in a game.

    settings reads the settings file again and set changes one line of it; either takes effect at
    once, except port, bind and data, which wait for a restart, and a setting a flag or the
    environment gives, which they go on overriding.

    clear takes every craft nobody is flying out of every game and out of the world the server
    hands out -- the broom for a world filling with spent stages. A name narrows it, with * and ?
    for wildcards: clear Rocket_*. Once the cleared world has been saved, everybody is put back on
    it. reload does that on its own, with the world as it stands; it is also the only thing that
    puts universe time back, since a game's own time comes down by loading a world and no other way.
    Nobody reconnects for either.

    protect <craft> keeps a craft out of every clear that does not name it exactly -- clear *
    and clear Station* leave it, clear Station takes it -- and out of reach of a player's Abandon
    and Delete. Two craft that dock are one, and protected if either was. unprotect <craft> takes
    it off the list and protected lists them; the list is protected.json beside the world.

    save <name> keeps the world under a name, in saves/ under the data folder, and load <name>
    puts one of those in place of the world for everybody where they stand: every craft as it was,
    universe time back to when it was kept. The world it replaces is kept first, as
    'before load <when>', so a load can be taken back by loading that; the newest five of those
    are held on to. saves lists them and delete <name> throws one away, those included. A KSA save zipped and copied into that folder is one of them. A save holds which
    craft were protected when it was made, and a load puts that list back with the world.
    """;

Dictionary<string, string> opts = [];
for (int i = 0; i < args.Length; i++)
{
    string a = args[i];
    if (a is "--help" or "-h")
    {
        Console.WriteLine(Usage);
        return 0;
    }
    if (!a.StartsWith("--", StringComparison.Ordinal))
    {
        Console.Error.WriteLine($"unexpected argument '{a}'; try --help");
        return 2;
    }
    string key = a[2..];
    if (key is "keep-time") opts[key] = "true";
    else if (i + 1 < args.Length) opts[key] = args[++i];
    else
    {
        Console.Error.WriteLine($"{a} needs a value; try --help");
        return 2;
    }
}

// A relay is not a server and takes none of the settings below: no file is read or written, and
// the real server's own options grow nothing an operator could set by accident.
if (opts.Remove("relay", out string? passTo))
{
    double Num(string name, double fallback) =>
        opts.Remove(name, out string? text) && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double d)
            ? d
            : fallback;

    double latency = Num("latency", 25.0);
    double jitter = Num("jitter", 0.0);
    double drop = Math.Clamp(Num("drop", 0.0), 0.0, 1.0);
    int front = (int)Num("port", 50200);
    string bindTo = opts.Remove("bind", out string? where) ? where : "0.0.0.0";
    if (opts.Count > 0)
    {
        Console.Error.WriteLine($"--relay takes none of --{string.Join(", --", opts.Keys)}; try --help");
        return 2;
    }

    string[] halves = passTo.Split(':');
    if (halves.Length is not 2
        || !int.TryParse(halves[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int upPort)
        || !IPAddress.TryParse(bindTo, out IPAddress? bindAt))
    {
        Console.Error.WriteLine("--relay wants host:port, and --bind an address");
        return 2;
    }
    IPAddress[] found = await Dns.GetHostAddressesAsync(halves[0]);
    if (found.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork) is not { } upAt)
    {
        Console.Error.WriteLine($"no address for '{halves[0]}'");
        return 2;
    }

    // Windows naps in whatever its timer resolution is, which is 15.6 ms by default: a one
    // millisecond sleep then overshoots a 25 ms delay by a third, and the relay held 33 ms against
    // the 25 it was asked for. This is what the knob exists for, and what every game calls on its
    // way up.
    if (OperatingSystem.IsWindows()) Timers.Fine();

    using Relay relay = new(new IPEndPoint(upAt, upPort), front, bindAt, latency, jitter, drop);
    Console.WriteLine($"relaying :{relay.Port} to {upAt}:{upPort}, holding every datagram "
                      + $"{latency:0.#} ms each way{(jitter > 0 ? $" give or take {jitter:0.#}" : "")}"
                      + $"{(drop > 0 ? $", dropping {drop:P1}" : "")}");
    Console.WriteLine($"a game joins {bindAt}:{relay.Port} and sees a round trip of about {latency * 2:0.#} ms");
    double said = 0.0;
    while (true)
    {
        relay.Pump();
        // A millisecond at a time while anything is in hand, because the nap is what the delay
        // overshoots by: at a 5 ms cap this held 31 ms against the 25 it was asked for. Idle, it
        // waits longer, since there is nothing to be late for. Either way the figure it reports is
        // the one it measured, so a run never has to take the asked-for number on trust.
        double next = relay.NextDueIn();
        if (next > 0.0015) Thread.Sleep(next > 0.02 ? 5 : 1);
        // The clock first: counting is what starts the next interval, so asked every pass it
        // reported the delay of whatever had gone through since the pass before, which was mostly
        // nothing, and said 0 ms.
        if (Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency - said > 15.0 && relay.Counts() is var now && now.Passed + now.Dropped > 0)
        {
            said = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
            Console.WriteLine($"{now.Games} game(s), {now.Passed} through, {now.Dropped} dropped, "
                              + $"{now.Waiting} in hand, held {now.MeanMs:0.#} ms on average");
        }
    }
}

// A test's instrument and not a setting: taken out here, before anything that reads the settings
// sees it, so the file an operator edits never grows a line for it.
string? tracePath = opts.Remove("trace", out string? traceTo) ? Path.GetFullPath(traceTo) : null;

string configPath = Path.GetFullPath(opts.Remove("config", out string? asked) ? asked : Settings.DefaultPath);

// The file as it stands, written first when there is none so there is one to edit. A server that
// cannot write beside itself -- a system install, say -- runs on its defaults and says where to
// point --config instead.
Dictionary<string, string> ReadFile()
{
    if (!File.Exists(configPath))
    {
        // A server with a world and no settings was set up before 28500 was the port, and its
        // firewall and its players' saved addresses say 50100: it stays there until it is told
        // otherwise, since nothing about moving by itself would fail where anybody would see.
        string dataHeld = Path.GetFullPath(Opt("data") ?? Settings.Find("data")!.Default);
        bool before = File.Exists(Path.Combine(dataHeld, "world.zip"));
        string template = before ? Settings.Write(Settings.Template(), Settings.Find("port")!, Wire.LegacyPort.ToString()) : Settings.Template();
        if (before) Console.WriteLine($"this server has a world from before the default port was {Wire.DefaultPort}: it stays on {Wire.LegacyPort} unless it is given another");
        try
        {
            File.WriteAllText(configPath, template);
            Console.WriteLine($"wrote the default settings to {configPath}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"no settings file, and none could be written at {configPath} ({e.Message}): give --config a path that can be");
            return before ? new() { ["port"] = Wire.LegacyPort.ToString() } : [];
        }
    }
    return Settings.Read(File.ReadAllText(configPath));
}

string? Opt(string name) =>
    opts.TryGetValue(name, out string? v) ? v : Environment.GetEnvironmentVariable(Settings.EnvironmentName(name));

foreach (string key in opts.Keys)
{
    if (key != "world" && Settings.Find(key) is null)
    {
        Console.Error.WriteLine($"no option --{key}; try --help");
        return 2;
    }
}

ServerOptions options;
IPAddress? bind;
string dataFolder;
// What each setting came to and from where, as this server took them up: what set lists, and what
// a reread of the file is measured against.
Dictionary<string, (string Value, string From)> started;
try
{
    started = Settings.Resolve(opts, Environment.GetEnvironmentVariable, ReadFile());
    (options, bind, dataFolder) = Settings.Options(started);
}
catch (FormatException e)
{
    Console.Error.WriteLine($"bad setting: {e.Message}; try --help");
    return 2;
}

WorldStore store = new(Path.GetFullPath(dataFolder));
Stopwatch watch = Stopwatch.StartNew();
double Now() => watch.Elapsed.TotalSeconds;

ServerLog serverLog = new(Path.Combine(Path.GetFullPath(dataFolder), "logs"));
void Say(string what)
{
    DateTime now = DateTime.Now;
    string line = $"{now:yyyy-MM-dd HH:mm:ss} {what}";
    Console.WriteLine(line);
    serverLog.Write(now, line);
}
// The one thing that ends this without a word through Say, and the thing most worth finding afterwards.
AppDomain.CurrentDomain.UnhandledException += (_, e) => Say($"stopped by an error: {e.ExceptionObject}");

GameServer server;
try
{
    if (Opt("world") is { } worldPath)
    {
        byte[] zip = WorldStore.Import(worldPath);
        string system = WorldStore.SystemOf(zip);
        store.Save(new Blob(BlobKind.World, "", 0, 0.0, zip), options.KsaBuild, [], system, timeKnown: false);
        Say($"world imported from {worldPath}: {Blob.Size(zip.Length)}{(system.Length > 0 ? $", in {system}" : "")}");
    }
    // Only when there is nothing: a world kept from the last run, or one just imported, is the world
    // this server has, and starting empty over the top of it would throw away what it was keeping.
    else if (options.EmptyWorld.Length > 0 && store.Load() is null && StockWorld.Zip(options.EmptyWorld) is { } empty)
    {
        store.Save(new Blob(BlobKind.World, "", 0, 0.0, empty), options.KsaBuild, [], options.EmptyWorld, timeKnown: false);
        Say($"starting with an empty world in {options.EmptyWorld}; the first player joins into it rather than giving theirs");
    }
    // Written into this assembly when it was built: see KsaBuild in Directory.Build.props.
    string builtFor = typeof(GameServer).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
        .OfType<System.Reflection.AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "KsaBuild")?.Value ?? "";
    options = options with { BuiltFor = builtFor };
    server = new GameServer(options, Now, store, bind);
}
catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or System.Net.Sockets.SocketException)
{
    Console.Error.WriteLine($"could not start: {e.Message}");
    return 1;
}

string Version = typeof(GameServer).Assembly.GetName().Version?.ToString(3) ?? "unknown";
// So a directory's log says which build asked it anything.
Listings.Agent = $"ksamp-server/{Version}";
// Made after the socket, which is where the port it is really on comes from: a server started on
// port 0 picks one, and the one it announces has to be the one it answers on.
Announcer announcer = new(options, server.Port, Now, Path.Combine(dataFolder, "directories-seen.txt"));

while (server.Said.TryDequeue(out string? early)) Say(early);
Say($"ksamp-server {Version}, speaking protocol {Wire.Version}"
    + (server.RequiredBuild.Length > 0 ? $", for players on KSA {server.RequiredBuild}" : ", for whichever KSA build its first player runs"));
Say($"settings: {configPath}");
Say($"{options.Name}: listening on UDP {(bind?.ToString() ?? "*")}:{server.Port}, up to {options.MaxPlayers} players{(options.Password.Length > 0 ? ", with a password" : "")}");
Say(server.HasWorld ? "a world is ready to hand out" : "no world yet: the first player to join gives the server theirs");
if (server.DiscordOn)
{
    // Every Discord user given a role, by the settings and by admins.json alike, each once.
    string[] admins = [.. options.DiscordAdmins.Concat(server.Admins.Names.Where(n => server.Admins.RoleOf(n) == Wire.Role.Admin).Select(server.Admins.DiscordOf)).Where(d => d.Length > 0).Distinct()];
    string[] trusted = [.. options.DiscordTrusted.Concat(server.Admins.Names.Where(n => server.Admins.RoleOf(n) == Wire.Role.Trusted).Select(server.Admins.DiscordOf)).Where(d => d.Length > 0).Distinct().Except(admins)];
    string[] operators = [.. options.DiscordOperators.Distinct()];
    admins = [.. admins.Except(operators)];
    trusted = [.. trusted.Except(operators)];
    Say($"players log in with Discord through {options.DiscordLogin}: {operators.Length} Discord operator{(operators.Length == 1 ? "" : "s")}, "
        + $"{admins.Length} admin{(admins.Length == 1 ? "" : "s")} and {trusted.Length} trusted");
    foreach ((string id, string setting) in server.ListedTwice())
    {
        Say($"Discord user {id} is in more than one of discord-operators, discord-admins and discord-trusted: {setting} is the one that counts, so take them out of the others");
    }
}
// Said at every start whichever way it is set, so an operator reading the log at least learns that
// the setting is there. A list nobody opts into is an empty list.
Say(announcer.Standing());

// Shared for reading, because whatever reads it does so while this is still writing.
ClockTrace? trace = null;
if (tracePath is not null)
{
    try
    {
        trace = new ClockTrace(new StreamWriter(new FileStream(tracePath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete)));
        Say($"tracing the clock to {tracePath}");
    }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
    {
        Console.Error.WriteLine($"could not start: --trace {tracePath}: {e.Message}");
        return 1;
    }
}
// The time of day, which is the one clock this process and a game on the same machine both read.
double Wall() => (DateTime.UtcNow - DateTime.UnixEpoch).TotalSeconds;

// A stop is asked for, then counted down on the players' screens and the world saved before the
// loop ends; asked for again, it ends at once. A redeploy that cut players off mid-flight lost
// two minutes of play and told nobody why.
CancellationTokenSource stop = new();
string? stopWhy = null;
void AskStop(string why)
{
    if (Interlocked.CompareExchange(ref stopWhy, why, null) is not null) stop.Cancel();
}
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    AskStop("the server is being stopped");
};
using PosixSignalRegistration term = PosixSignalRegistration.Create(PosixSignal.SIGTERM, c =>
{
    c.Cancel = true;
    AskStop("the server is restarting");
});

// Where an operator who has attached to the console is told how to leave it without stopping it.
string detach = File.Exists("/.dockerenv")
    ? "this is the server's console, not a shell: Ctrl+P then Ctrl+Q leaves it running; Ctrl+C, quit or exit stops it"
    : "this is the server's console, not a shell: Ctrl+C, quit or exit stops it";
HashSet<string> shellWords = new(StringComparer.Ordinal) { "docker", "ls", "cd", "ps", "sudo", "cat", "tail", "journalctl", "ssh", "git", "tofu", "systemctl" };

System.Collections.Concurrent.ConcurrentQueue<string> commands = new();
if (!Console.IsInputRedirected || Environment.GetEnvironmentVariable("KSAMP_STDIN") == "1")
{
    Thread reader = new(() =>
    {
        while (!stop.IsCancellationRequested)
        {
            string? line;
            try { line = Console.ReadLine(); }
            catch (IOException) { return; }
            if (line is null) return;
            if (line.Trim().Length > 0) commands.Enqueue(line.Trim());
        }
    }) { IsBackground = true, Name = "console" };
    reader.Start();
}

// What each command is for, in the order they are worth knowing. Beside the dispatcher rather than
// in it, so a command added without a line here is a command nobody is told about.
(string What, string Does)[] Commands =
[
    ("players", "list who is connected, what they're flying, their ping and how much of it is lost"),
    ("say <text>", "send a chat message from the server to everyone"),
    ("kick <name> [why]", "disconnect a player (they can rejoin); # and their number in players works as a name"),
    ("op <name>", "make a connected player an admin; they stay one when they rejoin, and on any machine if they logged in with Discord"),
    ("op discord:<id>", "make a Discord user an admin whenever they log in with Discord, whether or not they're connected"),
    ("trust <name>", "make a connected player trusted: clear, debris, remove, protect, rename, save, load and kick, but not delete, reload or roles"),
    ("trust discord:<id>", "make a Discord user trusted whenever they log in with Discord"),
    ("deop <name>", "take away a player's role, admin or trusted, whether or not they're connected"),
    ("deop discord:<id>", "take away a Discord user's role"),
    ("admins", "list the operators, admins and trusted players"),
    ("logs [days]", "operators only: download the server's log of today, or of the last few days up to 14, with addresses taken out"),
    ("playerlogs [name]", "console only: ask every player's game, or one player's, for its logs now, this session's included; kept under player-logs where collect-logs is on"),
    ("clear [name]", "remove every craft nobody is flying, except one a player here holds and has flown; clear Rocket_* removes only matching ones"),
    ("debris [name]", "remove only debris nobody is flying: broken-off pieces and craft with nothing to control them, such as spent stages"),
    ("remove <craft>", "remove one craft from every game, whoever owns it, unless it's being flown or protected"),
    ("protect <craft>", "keep a craft safe from clear, remove and being abandoned, even when named in full"),
    ("unprotect <craft>", "take a craft off the protected list"),
    ("protected", "list the protected craft"),
    ("rename <craft> -> <new>", "give a craft another name in every game; players rename their own with /rename <new>"),
    ("warpstops [power|life on|off]", "what stops a warp for everyone: a probe low on power (off by default), a crew low on air, water or food (on); without words, says which are on"),
    ("reload", "reload the world for everyone, which also resets universe time (alias: reset)"),
    ("save [name]", "save the world now; with a name, keep it as a named save"),
    ("saves", "list the named saves"),
    ("load <name>", "load a named save for everyone; the current world is saved first"),
    ("delete <name>", "delete a named save; it is kept in the bin for 30 days"),
    ("deleted", "list the saves deleted or saved over in the last 30 days"),
    ("restore <name>", "put a deleted save back, by its name in deleted"),
    ("fresh", "throw the world away and start an empty one, keeping it first as a 'before fresh' save"),
    ("status", "player count, craft count, universe time and network totals"),
    ("version", "server version, protocol version and required KSA build"),
];

// who is null for the console, and the player who typed it in a game otherwise: an admin asks for
// the same things, and hears the answer in their own chat rather than in a log they cannot see.
void Command(string line, GameServer.Player? who = null)
{
    // The first thing said back, which is what the audit log keeps of how it went.
    string? answered = null;
    void Answer(string text)
    {
        answered ??= text;
        if (who is null) Say(text);
        else server.Tell(who, text);
    }
    Run(line, who, Answer);
    // The password is kept out of a file that is read by whoever reads the log.
    string written = line.StartsWith("set password", StringComparison.OrdinalIgnoreCase) ? "set password (not written here)" : line;
    if (Permissions.Audits(line)) server.Audit.Write(who is null ? "console" : AuditLog.Who(who), written, answered ?? "");
}

void Run(string line, GameServer.Player? who, Action<string> Answer)
{
    string[] parts = line.Split(' ', 2, StringSplitOptions.TrimEntries);
    string rest = parts.Length > 1 ? parts[1] : "";
    switch (parts[0].ToLowerInvariant())
    {
        case "players" or "list":
            if (server.Players.Count == 0) Answer("nobody is playing");
            foreach (GameServer.Player p in server.Players.OrderBy(p => p.Id))
            {
                // Where a player is from goes to the console and nowhere else. An admin is a player
                // like any other, and being able to run a command is not being told everybody's
                // address; whoever is at the console has them in the log already.
                Answer($"  {p.Id,3} {p.Name,-24} {(p.Loaded ? "playing" : p.WaitingForWorld ? "waiting for the world" : "loading")}"
                    + $"{(p.Role > Wire.Role.Player ? $", {Permissions.Said(p.Role)}" : "")}"
                    + $"{(p.DiscordId.Length > 0 ? $", Discord {p.DiscordName} ({p.DiscordId})" : "")}"
                    + $"{(p.Controlling.Length > 0 ? $", flying {p.Controlling}" : "")}"
                    + $"{(p.Rtt >= 0f ? $", ping {p.Rtt * 1000.0:0} ms" : "")}"
                    + $"{(double.IsFinite(p.Loss) ? $", {p.Loss:0.#%} lost" : "")}"
                    + $"{(who is null ? $", from {p.At}" : "")}, KSA {p.KsaBuild}");
            }
            break;
        case "say":
            server.Announce(rest);
            Say($"<server> {rest}");
            break;
        case "kick":
            if (rest.Length == 0 || server.KickLine(rest) is null) Answer($"nobody called '{rest}': give a name, or # and the number players shows");
            break;
        case "op" or "trust" when rest.StartsWith("discord:", StringComparison.OrdinalIgnoreCase):
            string opId = rest["discord:".Length..].Trim();
            bool trusting = parts[0].Equals("trust", StringComparison.OrdinalIgnoreCase);
            string made = trusting ? "trusted" : "an admin";
            if (!Discord.IsSnowflake(opId)) Answer($"usage: {parts[0].ToLowerInvariant()} discord:<user id>, the number Discord's Copy User ID gives");
            else Answer($"Discord user {opId} ({(trusting ? server.TrustDiscord(opId) : server.OpDiscord(opId))}) is now {made}, whichever machine they log in with Discord from"
                + (server.DiscordOn ? "" : "; discord-login is empty, so nobody can log in with Discord until it is set"));
            break;
        case "op" or "trust" or "deop" when server.IsOperator(rest):
            Answer($"{rest} is an operator by the discord-operators setting: take them out of it to change that");
            break;
        case "op" or "trust":
            bool trust = parts[0].Equals("trust", StringComparison.OrdinalIgnoreCase);
            string role = trust ? "trusted" : "an admin";
            if (rest.Length == 0) Answer($"usage: {parts[0].ToLowerInvariant()} <name> (the player must be connected), or {parts[0].ToLowerInvariant()} discord:<user id>");
            else if ((trust ? server.Trust(rest) : server.Op(rest)) is not { } opped) Answer($"nobody called '{rest}' is connected: a player has to be online to be made {role}, or {parts[0].ToLowerInvariant()} discord:<user id>");
            else Answer($"{opped} is now {role}, and will stay so when they rejoin"
                + (server.Admins.DiscordOf(opped) is { Length: > 0 } did ? $", from any machine they log in with Discord on (Discord user {did})" : "; their old token works until their game has saved the new one"));
            break;
        case "deop" when rest.StartsWith("discord:", StringComparison.OrdinalIgnoreCase) && server.RoleBySetting(rest["discord:".Length..].Trim()) > Wire.Role.Player:
            string setId = rest["discord:".Length..].Trim();
            Answer($"Discord user {setId} is {Permissions.Said(server.RoleBySetting(setId))} by the {server.SettingFor(setId)} setting: take them out of it to deop them");
            break;
        case "deop" when rest.StartsWith("discord:", StringComparison.OrdinalIgnoreCase):
            string deopId = rest["discord:".Length..].Trim();
            Answer(server.DeopDiscord(deopId) is { } was
                ? $"Discord user {deopId} ({was}) is no longer an admin or trusted"
                : $"Discord user {deopId} was neither an admin nor trusted");
            break;
        case "deop":
            if (rest.Length == 0) Answer("usage: deop <name> (they don't need to be connected), or deop discord:<user id>");
            // Not the sentence the server logs for itself, or the console says it twice.
            else Answer(server.Deop(rest)
                ? $"{rest} is no longer an admin or trusted"
                : $"{rest} was neither an admin nor trusted");
            break;
        case "admins":
            string Ids(string[] ids) => string.Join(", ", ids.Select(id => server.Players.FirstOrDefault(p => p.DiscordId == id) is { } here ? $"{id} ({here.Name})" : id));
            string Named(Wire.Role r) => string.Join(", ", server.Admins.Names.Where(n => server.Admins.RoleOf(n) == r)
                                                                .Select(n => server.Admins.DiscordOf(n) is { Length: > 0 } d ? $"{n} (Discord {d})" : n));
            if (server.Options.DiscordOperators.Length > 0) Answer($"operators by the discord-operators setting: {Ids(server.Options.DiscordOperators)}");
            if (server.Options.DiscordAdmins.Length > 0) Answer($"admins by the discord-admins setting: {Ids(server.Options.DiscordAdmins)}");
            if (server.Options.DiscordTrusted.Length > 0) Answer($"trusted by the discord-trusted setting: {Ids(server.Options.DiscordTrusted)}");
            if (Named(Wire.Role.Admin) is { Length: > 0 } admins) Answer($"admins: {admins}");
            if (Named(Wire.Role.Trusted) is { Length: > 0 } trusted) Answer($"trusted: {trusted}");
            if (server.Admins.Names.Count == 0 && server.Options.DiscordAdmins.Length == 0 && server.Options.DiscordTrusted.Length == 0 && server.Options.DiscordOperators.Length == 0)
            {
                Answer("there are no admins yet: op <name> makes a connected player one, op discord:<user id> a Discord user, and trust does the same for trusted");
            }
            break;
        case "reload" or "reset":
            int put = server.ReloadAll("an admin asked for it");
            Answer(put == 0
                ? server.HasWorld ? "nobody is connected to reload the world for" : "there is no world to reload yet"
                : $"reloading the world for {put} player{(put == 1 ? "" : "s")}: their games will load it and rejoin");
            break;
        case "clear" or "sweep":
            List<string> swept = server.Sweep(rest);
            // What the server knew of is only ever part of it: most of a world's debris was claimed
            // by nobody, so it is the games that find it, each in its own world.
            // What the sweep found here is logged by the server itself, detail and all; this is
            // only the console answering the operator who typed it.
            Answer($"clearing craft matching '{(rest.Length > 0 ? rest : "*")}' from every game, except ones being flown"
                + $"{(swept.Count > 0 ? $" ({swept.Count} known to the server)" : "")}");
            break;
        case "debris":
            server.SweepDebris(rest);
            Answer($"clearing debris matching '{(rest.Length > 0 ? rest : "*")}' from every game, except what is being flown or is protected");
            break;
        case "remove":
            Answer(server.RemoveCraft(rest, who));
            break;
        case "protect":
            Answer(server.Protect(rest, who));
            break;
        case "unprotect":
            Answer(server.Unprotect(rest, who));
            break;
        case "rename":
            Answer(server.Rename(rest, who));
            break;
        case "warpstops":
            WarpStops(rest, Answer);
            break;
        case "protected":
            if (server.Protected.Names.Count == 0) Answer("no craft are protected; protect <craft> adds one");
            // A line each: a chat line is two hundred characters, and a list in one is cut short.
            foreach (string name in server.Protected.Names.Order()) Answer($"  {name}");
            break;
        case "save" or "snapshot" when rest.Length > 0:
            Answer(server.Keep(rest, who));
            break;
        case "saves":
            IReadOnlyList<SavedWorld> kept = server.Saves.List();
            if (kept.Count == 0) Answer("there are no saves yet; save <name> makes one");
            foreach (SavedWorld s in kept)
            {
                Answer($"  {s.Name,-28} {s.SavedUtc:yyyy-MM-dd HH:mm} UTC, {Blob.Size(s.Bytes)}"
                    + $"{(s.Universe > 0 ? $", universe time {s.Universe:F0} s" : "")}"
                    + $"{(s.System.Length > 0 ? $", {s.System}" : "")}"
                    + $"{(s.Auto ? ", automatic" : s.By.Length > 0 ? $", by {s.By}" : ", copied in by hand")}");
            }
            break;
        case "load":
            Answer(rest.Length == 0 ? "usage: load <name> (saves lists the names)" : server.LoadSave(rest, who));
            break;
        case "delete":
            Answer(rest.Length == 0 ? "usage: delete <name> (saves lists the names)" : server.DeleteSave(rest, who));
            break;
        case "deleted":
            IReadOnlyList<(string Name, DateTime WentUtc, long Bytes)> binned = server.Saves.Binned();
            if (binned.Count == 0) Answer($"nothing has been deleted or saved over in the last {SaveShelf.BinDays} days");
            foreach ((string name, DateTime went, long bytes) in binned)
            {
                Answer($"  {name}, {Blob.Size((int)Math.Min(bytes, int.MaxValue))}, kept until {went.AddDays(SaveShelf.BinDays):yyyy-MM-dd}");
            }
            if (binned.Count > 0) Answer("restore <name> puts one back, under the name it had");
            break;
        case "restore":
            Answer(rest.Length == 0 ? "usage: restore <name> (deleted lists them)"
                : server.Saves.Restore(rest) is { } back ? $"'{back}' is back among the saves" : $"nothing called '{rest}' in the bin: deleted lists what is");
            if (rest.Length > 0) server.SaySaves();
            break;
        case "save" or "snapshot":
            server.SnapshotNow();
            Answer(server.Players.Any(p => p.Loaded) ? "asked the longest-connected player for a fresh save" : "nobody is in the world to save it");
            break;
        case "version":
            // The protocol, not just the release: it is the number that decides who can join, and the
            // one an operator needs when a player says they were refused by name.
            Answer($"ksamp-server {Version}, protocol {Wire.Version}, "
                + (server.RequiredBuild.Length > 0 ? $"for KSA {server.RequiredBuild}" : "any KSA build until a world says otherwise")
                + (server.Options.KsaBuild.Length > 0 && server.Options.BuiltFor.Length > 0 && server.Options.KsaBuild != server.Options.BuiltFor
                    ? $" by its ksa-build setting, and built for {server.Options.BuiltFor}" : ""));
            break;
        // The server already refuses this from a game; this is the console's own guard as well.
        case "playerlogs" when who is null:
            Answer(server.AskLogs(rest, who is null ? "asked at the server's console" : $"asked by {who.Name}"));
            break;
        case "logs":
            int days = rest.Length == 0 ? 1 : int.TryParse(rest, out int asked) && asked > 0 ? Math.Min(asked, LogText.MostDays) : 0;
            string[] logDays = serverLog.Days();
            if (days == 0) Answer($"usage: logs [days], from 1 to {LogText.MostDays}");
            // The console has the files, and the lines themselves are its own scrollback.
            else if (who is null) Answer($"the log is kept a file a day in {serverLog.Folder}, the newest {LogText.MostDays} days, and the audit log at {server.Audit.Path}");
            else if (logDays.Length == 0) Answer("this server has kept no log yet");
            else
            {
                string[] sent = [.. logDays.TakeLast(days)];
                string covers = sent.Length == 1 ? sent[0] : $"{sent[0]} to {sent[^1]}";
                string audit = File.Exists(server.Audit.Path) ? File.ReadAllText(server.Audit.Path) : string.Join(Environment.NewLine, server.Audit.Lines);
                // The audit log first: it is short, and it is who did what, which is most of what is asked.
                server.SendLog(who, $"==== audit: who changed the world, a save or a role ====\n{audit}\n{serverLog.Read(days)}", covers);
                Answer($"sending the log of {covers}: it opens on your machine when it has arrived");
            }
            break;
        case "status":
            double u = server.UniverseClock.Now(Now());
            Answer($"{server.Players.Count} players, {server.CraftCount} craft known, universe time {(server.UniverseClock.Known ? $"{u:F1} s" : "not yet known")}"
                + $"{(server.UniverseClock.Running ? "" : " (held)")}, world {(server.World is { } w ? Blob.Size(w.Data.Length) : "none")}"
                + $", {server.Socket.Received} datagrams in, {server.Socket.Sent} out");
            break;
        // One command a line. All of them on one was unreadable, and the three that needed saying
        // more than their name said it underneath, which left the rest looking like they needed none.
        case "help" or "?":
            // Said as it has to be typed: bare at the console, behind a / by an admin in a game.
            string slash = who is null ? "" : "/";
            // In a game, only what this player may run: a list of commands they would be refused is a list of refusals.
            foreach ((string what, string does) in Commands.Where(c => who is null || (Permissions.Need(c.What) <= who.Role && !Permissions.OnlyAtTheConsole(c.What))))
            {
                Answer($"  {slash}{what.PadRight(18)} {does}");
            }
            if (who is null)
            {
                Answer($"  {"settings".PadRight(18)} read the settings file again");
                Answer($"  {"set <key> <value>".PadRight(18)} change a setting and keep it in the file; set alone lists them");
                Answer($"  {"quit [why]".PadRight(18)} stop the server, after counting the players down; again to stop at once");
                Answer($"  {detach}");
            }
            else Answer("  quit, settings and set can only be run from the server console");
            break;
        // An admin's as well as the console's (Permissions): what it throws away is kept first as a
        // "before fresh" save, which load brings back.
        case "fresh":
            Answer(server.Fresh(who is null ? "the operator started the world over" : $"{who.Name} started the world over", who));
            break;
        // The console's alone, as quit is: an admin who could set the password could lock every
        // other player out, and one who could set the data folder could point it anywhere.
        case "settings" when who is null:
            Reapply(null);
            break;
        case "set" when who is null:
            Set(rest);
            break;
        case "settings" or "set":
            Answer("settings and set can only be run from the server console");
            break;
        case "quit" or "exit" or "stop":
            // The console's alone: a server nobody can start again is not something to hand to an admin
            // who meant to leave the world rather than end it.
            if (who is not null) Answer("quit can only be run from the server console");
            else AskStop(rest.Length > 0 ? rest : "the operator stopped the server");
            break;
        default:
            Answer($"no command '{parts[0]}'; try help");
            // docker attach and docker ps were typed into this console, by somebody who took it for
            // their shell and went on to type fresh twice.
            if (who is null && shellWords.Contains(parts[0])) Answer(detach);
            break;
    }
}

// The settings file read again, with one line of it changed first if asked, and what changed put
// to the running server. A flag or the environment still wins over the file, and port, bind and
// data stay as the server was started with until it is started again.
// The values not to put in a log, which is where the console goes.
string Shown(string key, string value) =>
    key is "password" ? (value.Length > 0 ? "(set)" : "(none)") : $"'{value}'";

void Reapply((Settings.Setting Setting, string Value)? change)
{
    Dictionary<string, (string Value, string From)> next;
    ServerOptions nextOptions;
    try
    {
        if (change is { } c)
        {
            string text = File.Exists(configPath) ? File.ReadAllText(configPath) : Settings.Template();
            string changed = Settings.Write(text, c.Setting, c.Value);
            // Checked before it is written, so a bad value never reaches the file.
            Settings.Options(Settings.Resolve(opts, Environment.GetEnvironmentVariable, Settings.Read(changed)));
            File.WriteAllText(configPath, changed);
        }
        next = Settings.Resolve(opts, Environment.GetEnvironmentVariable, Settings.Read(File.ReadAllText(configPath)));
        (nextOptions, _, _) = Settings.Options(next);
    }
    catch (Exception e) when (e is FormatException or IOException or UnauthorizedAccessException)
    {
        Say($"settings not changed: {e.Message}");
        return;
    }
    foreach (Settings.Setting s in Settings.All)
    {
        (string value, string from) = next[s.Key];
        if (from is not ("the settings file" or "its default"))
        {
            if (change?.Setting == s) Say($"{s.Key} is written to the file, but {from} still gives it as {Shown(s.Key, value)}");
            continue;
        }
        if (value == started[s.Key].Value) continue;
        Say(s.Live ? $"{s.Key} is now {Shown(s.Key, value)}" : $"{s.Key} is {Shown(s.Key, value)} in the file; a restart takes it up");
    }
    server.Reconfigure(nextOptions);
    announcer.Reconfigure(nextOptions);
    foreach ((string key, (string Value, string From) v) in next) if (Settings.Find(key)!.Live) started[key] = v;
}

// The two warp stops, by a trusted player as well as the console: written to the settings file as
// set would, so they outlast a restart, and put to the running server at once.
void WarpStops(string rest, Action<string> Answer)
{
    string[] words = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    string Said(bool on) => on ? "on" : "off";
    if (words.Length == 0)
    {
        Answer($"a warp stops for everyone for: low power {Said(server.Options.WarpStopsPower)}, low air, water or food {Said(server.Options.WarpStopsLifeSupport)}; warpstops power|life on|off changes one");
        return;
    }
    string? key = words[0].ToLowerInvariant() switch
    {
        "power" => "warp-stops-power",
        "life" or "lifesupport" or "life-support" or "food" or "water" or "air" => "warp-stops-life-support",
        _ => null,
    };
    bool? on = words.Length == 2 ? words[1].ToLowerInvariant() switch { "on" or "true" or "yes" => true, "off" or "false" or "no" => false, _ => null } : null;
    if (key is null || on is null)
    {
        Answer("warpstops power on|off, or warpstops life on|off");
        return;
    }
    Reapply((Settings.Find(key)!, on.Value ? "true" : "false"));
    bool now = key == "warp-stops-power" ? server.Options.WarpStopsPower : server.Options.WarpStopsLifeSupport;
    Answer(now == on.Value
        ? $"a warp {(on.Value ? "now stops" : "no longer stops")} for everyone when a {(key == "warp-stops-power" ? "probe runs low on power" : "crew runs low on air, water or food")}"
        : $"not changed: the server's environment or command line sets {key}, which the settings file cannot override");
}

void Set(string rest)
{
    string[] kv = rest.Split(' ', 2, StringSplitOptions.TrimEntries);
    if (kv[0].Length == 0)
    {
        foreach (Settings.Setting s in Settings.All)
        {
            Say($"  {s.Key.PadRight(21)} {Shown(s.Key, started[s.Key].Value)}, from {started[s.Key].From}");
        }
        return;
    }
    if (Settings.Find(kv[0]) is not { } setting)
    {
        Say($"no setting '{kv[0]}'; set alone lists them");
        return;
    }
    Reapply((setting, kv.Length > 1 ? kv[1] : ""));
}

// Ticked often enough that a state is passed on within a frame of its arriving.
const int TickMs = 5;
// Long enough for a game to write and send a world of a few hundred KB; a host stopping this process gives it only so long.
const double LastSaveWithinSeconds = 5.0;
// When the countdown ends, and then the universe time a last save has to reach and how long it is waited for.
double stopAt = double.NaN, saveUntil = double.NaN;
double? lastSave = null;
while (!stop.IsCancellationRequested)
{
    try
    {
        // Before the commands as well as the tick: a reload moves the clock as surely as a warp does.
        trace?.Before(server, Now(), Wall());
        while (commands.TryDequeue(out string? c)) Command(c);
        while (server.Asked.TryDequeue(out (GameServer.Player Who, string Line) a)) Command(a.Line, a.Who);
        server.Tick();
        trace?.After(server, Now(), Wall());
        announcer.Tick();
        while (server.Said.TryDequeue(out string? s)) Say(s);
        while (announcer.Said.TryDequeue(out string? s)) Say(s);
        if (Volatile.Read(ref stopWhy) is { } why && double.IsNaN(stopAt))
        {
            double notice = server.AnyonePlaying ? server.Options.StopNoticeSeconds : 0.0;
            if (notice > 0.0) server.Close(notice, why);
            else Say($"stopping: {why}");
            stopAt = Wall() + notice;
        }
        if (Wall() >= stopAt)
        {
            if (double.IsNaN(saveUntil))
            {
                lastSave = server.AskLastSave();
                saveUntil = Wall() + LastSaveWithinSeconds;
            }
            if (lastSave is not { } universe || server.SavedSince(universe)) break;
            if (Wall() > saveUntil)
            {
                Say("stopping without a last save: nobody gave one in time");
                break;
            }
        }
    }
    catch (Exception e)
    {
        Say($"error: {e}");
    }
    try { await Task.Delay(TickMs, stop.Token); }
    catch (TaskCanceledException) { }
}

Say("shutting down");
// The goodbye before the directories: withdrawing takes seconds, and a host stopping this
// process does not wait long.
server.Dispose();
announcer.Dispose();
while (announcer.Said.TryDequeue(out string? last)) Say(last);
return 0;

static class Timers
{
    // DllImport rather than LibraryImport: the generated marshalling for the latter is unsafe code,
    // and this project does not compile with /unsafe for one call that takes an integer.
    [DllImport("winmm.dll", EntryPoint = "timeBeginPeriod")]
    private static extern uint BeginPeriod(uint ms);

    /// <summary>Asks Windows for a one-millisecond timer, so a sleep is about as long as it says.</summary>
    public static void Fine()
    {
        try { BeginPeriod(1); }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }
    }
}
