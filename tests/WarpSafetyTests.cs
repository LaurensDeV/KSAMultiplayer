using KSAMultiplayer.Server;
using Xunit;

namespace KSAMultiplayer.Tests;

/// <summary>
/// A warp that runs away from the games in it, and a clock left far ahead of all of them: what
/// ksamp.gg's logs of 2026-11-28 and 2026-11-30 showed, a lone player's warp climbing to 100000x
/// while their game flew a fraction of it, and the clock then 49 and 10 days past every game.
/// </summary>
public class WarpSafetyTests
{
    private static Client Seed(Rig rig, string name = "Alice", double universe = 5000)
    {
        Client a = rig.Join(name);
        rig.Until(() => a.Joined && a.SnapshotWanted is not null, what: "the server to ask for a world");
        a.SnapshotWanted = null;
        a.Upload(new Blob(BlobKind.World, "", a.Id, universe, Rig.FakeWorld()));
        rig.Until(() => rig.Server.HasWorld && rig.Server.Players.First(p => p.Id == a.Id).Loaded, what: "the world to arrive");
        return a;
    }

    private static Client JoinAndLoad(Rig rig, string name)
    {
        Client b = rig.Join(name);
        rig.Until(() => b.Blobs.Any(x => x.Kind == BlobKind.World), seconds: 20, what: $"{name} to get the world");
        b.SayLoaded(b.Blobs.First(x => x.Kind == BlobKind.World).Universe);
        rig.Until(() => rig.Server.Players.First(p => p.Id == b.Id).Loaded, what: $"{name} to load");
        return b;
    }

    /// <summary>
    /// A game that flies five times real time at most, and says nothing of it, as a game whose KSA
    /// thinks it is coping does. Its world goes on as fast as it can towards the server's time,
    /// and its lateness is the difference, so a clock taken back is a game level again.
    /// </summary>
    private sealed class SlowGame(Rig rig, Client c, double most)
    {
        private double _universe = rig.Server.UniverseClock.Now(rig.Now()), _at = rig.Now();

        public void Fly()
        {
            double now = rig.Now(), server = rig.Server.UniverseClock.Now(now);
            _universe = Math.Min(server, _universe + (most * (now - _at)));
            _at = now;
            c.Late = server - _universe;
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ALoneAskersWarpIsFlownAtWhatTheirGameFliesLookingOrNot(bool here)
    {
        using Rig rig = new();
        Client a = Seed(rig);
        a.Here = here;
        rig.Until(() => rig.Server.Players.All(p => p.Here == here), what: "the server to hear where Alice is looking");
        SlowGame game = new(rig, a, most: 5.0);

        a.AskWarp(1000.0);
        rig.Until(() => rig.Server.Warp.Phase == Wire.WarpPhase.Running, what: "the warp to run");
        double fastest = 0.0, worst = 0.0;
        double until = rig.Now() + 14.0;
        while (rig.Now() < until)
        {
            game.Fly();
            rig.Tick();
            fastest = Math.Max(fastest, rig.Server.UniverseClock.Speed);
            worst = Math.Max(worst, a.Late);
            Thread.Sleep(5);
        }

        // Asked for a thousand, and never far past what Alice's game was seen to fly; and never
        // further ahead of it than it flies in a few dozen of its own seconds. Unbounded, the climb
        // reaches 1.5^14, near three hundred, and the clock is thousands of seconds ahead.
        Assert.InRange(fastest, 1.0, 15.0);
        Assert.InRange(worst, 0.0, 300.0);

        a.AskWarp(1.0);
        rig.Until(() => rig.Server.Warp.Phase == Wire.WarpPhase.None, what: "the warp to end");
        Assert.Contains(rig.Server.Said, s => s.StartsWith("the warp ran") && s.Contains("Alice's game"));
    }

    /// <summary>
    /// KSA stops a game's warp for a crew running low and, if the server says so, for a probe low on
    /// power; in a shared world that is the server's to do for everyone. By default the first does
    /// and the second does not, as the players who asked for it chose.
    /// </summary>
    [Theory]
    [InlineData(false, false, true)]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    public void AWarpStopsForEveryoneWhereTheServerSaysKsaWouldHaveStoppedIt(bool powerStops, bool lifeStops, bool defaults)
    {
        using Rig rig = new(defaults ? new ServerOptions() : new ServerOptions { WarpStopsPower = powerStops, WarpStopsLifeSupport = lifeStops });
        if (defaults) (powerStops, lifeStops) = (false, true);
        Client a = Seed(rig);
        Client b = JoinAndLoad(rig, "Bob");
        a.AskWarp(10.0);
        rig.Until(() => b.WarpWantsAnswer, what: "Bob to be asked");
        b.VoteWarp(true);
        rig.Until(() => rig.Server.Warp.Phase == Wire.WarpPhase.Running, what: "the warp to run");

        b.SayWarpStop(Wire.WarpStopFor.Power, "Probe: probe core power runs out in 10m");
        rig.For(1.0);
        Assert.Equal(powerStops ? Wire.WarpPhase.None : Wire.WarpPhase.Running, rig.Server.Warp.Phase);
        if (powerStops)
        {
            Assert.Contains(rig.Server.Said, s => s == "the warp stopped for Bob: Probe: probe core power runs out in 10m");
            return;
        }
        Assert.Contains(rig.Server.Said, s => s.StartsWith("Bob's game would stop the warp") && s.EndsWith("which this server does not stop for"));

        b.SayWarpStop(Wire.WarpStopFor.LifeSupport, "Polar I: Water runs out in 2h");
        rig.For(1.0);
        Assert.Equal(lifeStops ? Wire.WarpPhase.None : Wire.WarpPhase.Running, rig.Server.Warp.Phase);
    }

    [Fact]
    public void EveryGameFarBehindTheClockBringsItBackToTheOneFurthestAlong()
    {
        using Rig rig = new();
        Client a = Seed(rig);
        Client b = JoinAndLoad(rig, "Bob");
        int Back() => rig.Server.Said.Count(s => s.Contains("so the clock goes back to"));

        // One game level is the clock being right, however far behind the other is.
        (a.Late, b.Late) = (0.0, 5000.0);
        rig.Until(() => rig.Server.Players.Any(p => p.Id == b.Id && p.Late > 4000.0), what: "the server to hear how far behind Bob is");
        rig.For(2.0);
        Assert.Equal(0, Back());

        // Both far behind is time nobody flew, and it is taken back to Alice's.
        double before = rig.Server.UniverseClock.Now(rig.Now()), at = rig.Now();
        (a.Late, b.Late) = (3000.0, 5000.0);
        rig.Until(() => Back() == 1, what: "the clock to go back");
        double gone = before + (rig.Now() - at) - rig.Server.UniverseClock.Now(rig.Now());
        (a.Late, b.Late) = (0.0, 2000.0);
        Assert.InRange(gone, 2900.0, 3100.0);
        Assert.Contains(rig.Server.Said, s => s.Contains("goes back to Alice's"));

        // And once only: what each game says afterwards is about the clock it has gone back to.
        rig.For(2.0);
        Assert.Equal(1, Back());
    }
}
