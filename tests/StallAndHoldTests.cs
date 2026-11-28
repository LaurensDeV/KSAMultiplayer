using System.Net;
using KSAMultiplayer.Server;
using Xunit;

namespace KSAMultiplayer.Tests;

/// <summary>
/// What ksamp.gg's logs of 2026-11-26 to 28 showed going wrong around a game that stood still, a
/// player coming back, a protected station and a warp: each driven over loopback.
/// </summary>
public class StallAndHoldTests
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
    /// A socket nobody has read for minutes keeps the newest of what came. It kept the oldest, so a
    /// game whose frame loop came back after a three-minute stall read a datagram minutes old as the
    /// last it had heard of the server, and left in the same millisecond.
    /// </summary>
    [Fact]
    public void AQueueNobodyReadsKeepsTheNewest()
    {
        double now = 0.0;
        using Udp to = new(0, () => now, "to", IPAddress.Loopback);
        using Udp from = new(0, () => now, "from", IPAddress.Loopback);
        IPEndPoint at = new(IPAddress.Loopback, to.Port);
        const int sent = 6000;
        for (int i = 0; i < sent; i++)
        {
            from.Send(new Wire.Ping(i, 0f, 0f, 0f, true, ""), at);
            // Paced, so the reader is what drops and not the machine's own buffer.
            if (i % 200 == 199) Thread.Sleep(5);
        }
        DateTime until = DateTime.UtcNow.AddSeconds(5);
        while (to.Received < sent && DateTime.UtcNow < until) Thread.Sleep(10);

        double newest = -1.0;
        int read = 0;
        while (to.TryReceive(out (byte[] Data, IPEndPoint From, double Arrived) d))
        {
            read++;
            if (Wire.Read(d.Data, out _) is Wire.Ping p) newest = Math.Max(newest, p.Sent);
        }
        // Past what the queue holds, which is all a queue that kept the oldest would have: the
        // very last can be lost by the machine itself, which is no fault here.
        Assert.InRange(read, 1, 4096);
        Assert.True(newest >= sent - 100, $"the newest read was {newest} of {sent}");
    }

    /// <summary>
    /// A game that stood still is held in the world by its keepalive, which goes on speaking for it
    /// after the frame loop has stopped pinging. When the same game says hello again from the same
    /// machine, the seat its keepalive holds is its own, and it takes its name back rather than
    /// joining beside it as "Alice 2".
    /// </summary>
    [Fact]
    public void AGameComingBackFromAStallTakesItsSeatFromItsKeepalive()
    {
        using Rig rig = new();
        Client a = Seed(rig);
        Client b = JoinAndLoad(rig, "Bob");

        // Alice's frame loop stops and her keepalive goes on. Ten seconds of it, a step at a time
        // long enough in real time for the keepalive to speak and Bob to ping.
        rig.Clients.Remove(a);
        for (int i = 0; i < 10; i++)
        {
            rig.Skip(1.0, real: 0.15);
            b.Update();
        }
        Assert.Contains(rig.Server.Players, p => p.Id == a.Id);

        Client back = rig.Join("Alice");
        rig.Until(() => back.Joined, what: "Alice joining again");
        Assert.DoesNotContain(rig.Server.Players, p => p.Name == "Alice 2");
        Assert.Contains(rig.Server.Players, p => p.Id == back.Id && p.Name == "Alice");
        Assert.DoesNotContain(rig.Server.Players, p => p.Id == a.Id && p.At.Port == a.Socket.Port);
        a.Dispose();
    }

    /// <summary>
    /// A game that has lost word of the server says so on the way out: a server that is there after
    /// all lets go of the seat then, rather than holding it while the game joins again beside it.
    /// </summary>
    [Fact]
    public void AGameThatLosesWordOfTheServerSaysGoodbye()
    {
        using Rig rig = new();
        Client a = Seed(rig);
        Client b = JoinAndLoad(rig, "Bob");

        // Alice hears nothing for more than ten seconds while her own words still go out.
        rig.Server.Socket.Loss = 1.0;
        double until = rig.Now() + 12.0;
        while (a.Joined && rig.Now() < until)
        {
            rig.Skip(0.5, real: 0.02);
            a.Update();
        }
        Assert.False(a.Joined);
        rig.Server.Socket.Loss = 0.0;
        rig.Until(() => rig.Server.Players.All(p => p.Name != "Alice"), what: "the server to let go of Alice's seat");
        Assert.Contains(rig.Server.Said, s => s.Contains("Alice has left"));
    }

    /// <summary>
    /// The hold on a player's craft does not run out while that player's game is in the roster
    /// again and still loading the world: three ran out under a game on its way back on ksamp.gg.
    /// </summary>
    [Fact]
    public void ACraftIsKeptForAPlayerStillLoadingWhenTheHoldRunsOut()
    {
        using Rig rig = new(new ServerOptions { KeptAway = 1.0 });
        Client a = Seed(rig);
        Client b = JoinAndLoad(rig, "Bob");
        b.Claim("Rover", controlling: true, made: false);
        rig.Until(() => rig.Server.OwnerOf("Rover") == b.Id, what: "Bob to fly the rover");
        b.Dispose();
        rig.Clients.Remove(b);
        rig.Until(() => rig.Server.OwnerOf("Rover") == Wire.Away, what: "the rover to be kept for Bob");

        Client again = rig.Join("Bob");
        rig.Until(() => again.Blobs.Any(x => x.Kind == BlobKind.World), seconds: 20, what: "Bob to get the world again");
        rig.For(2.5);
        Assert.Equal(Wire.Away, rig.Server.OwnerOf("Rover"));

        again.SayLoaded(again.Blobs.First(x => x.Kind == BlobKind.World).Universe);
        rig.Until(() => rig.Server.OwnerOf("Rover") == again.Id, what: "Bob to have the rover again");
        Assert.DoesNotContain(rig.Server.Said, s => s.Contains("so Rover is nobody's now"));
    }

    /// <summary>
    /// A protected craft is not handed to a passer-by watching it ten seconds after its owner looked
    /// away, as an unprotected one is: thirty seconds, at the least.
    /// </summary>
    [Fact]
    public void AProtectedCraftStaysItsOwnersLonger()
    {
        using Rig rig = new(new ServerOptions { LapseWithin = 1.0, WatchToTake = 0.5 });
        Client a = Seed(rig);
        Client b = JoinAndLoad(rig, "Bob");
        a.Claim("Station", controlling: true, made: false);
        a.Claim("Rocket", controlling: true, made: false);
        a.Claim("Lander", controlling: true, made: false);
        rig.Until(() => rig.Server.OwnerOf("Station") == a.Id && rig.Server.OwnerOf("Lander") == a.Id, what: "Alice to hold all three");
        rig.Server.Protect("Station");

        b.Watching = "Station";
        rig.For(4.0);
        Assert.Equal(a.Id, rig.Server.OwnerOf("Station"));

        // An unprotected one goes as it always did.
        b.Watching = "Rocket";
        rig.Until(() => rig.Server.OwnerOf("Rocket") == 0, seconds: 10.0, what: "the rocket to be let go of");

        // And the protected one after thirty seconds away from it.
        b.Watching = "Station";
        rig.For(1.0);
        for (int i = 0; i < 15; i++)
        {
            rig.Skip(2.0, real: 0.05);
            rig.Tick();
        }
        rig.Until(() => rig.Server.OwnerOf("Station") == 0, seconds: 10.0, what: "the station to be let go of at last");
        Assert.Contains(rig.Server.Said, s => s.Contains("Station is Bob's to take: Alice has not been near it for 30 s"));
    }

    /// <summary>
    /// The asker asking again for more does not throw away a ceiling a machine has only just hit:
    /// an ask of 30x a moment after a room fell to 3.8x was run at 30x.
    /// </summary>
    [Fact]
    public void AskingAgainDoesNotLeapPastACeilingJustFound()
    {
        using Rig rig = new();
        Client a = Seed(rig);
        Client b = JoinAndLoad(rig, "Bob");
        (a.Can, b.Can) = (40.0, 40.0);
        rig.Until(() => rig.Server.Players.All(p => p.Can > 30.0), seconds: 10.0, what: "both to say what they can fly");

        a.AskWarp(10.0);
        rig.Until(() => b.WarpWantsAnswer, what: "Bob to be asked");
        b.VoteWarp(true);
        rig.Until(() => rig.Server.Warp.Phase == Wire.WarpPhase.Running, what: "the warp to run");

        // Bob's machine says it flies forty, and is losing ground all the same: the world falls for
        // his lateness, and the ceiling is where it fell from.
        rig.Until(() => rig.Server.UniverseClock.Speed > 9.0, seconds: 10.0, what: "the warp to reach ten");
        b.Late = 100.0;
        rig.Until(() => rig.Server.UniverseClock.Speed < 7.0, seconds: 10.0, what: "the world to fall for Bob");
        b.Late = 0.0;

        // Climbed to from there a step a second, as the governor does, and not leapt to.
        a.AskWarp(30.0);
        rig.For(1.0);
        Assert.Equal(Wire.WarpPhase.Running, rig.Server.Warp.Phase);
        Assert.InRange(rig.Server.UniverseClock.Speed, 1.0, 20.0);
    }

    /// <summary>A warp cancelled for want of an answer says whose answer it wanted.</summary>
    [Fact]
    public void AWarpNobodyAnsweredSaysWho()
    {
        using Rig rig = new(new ServerOptions { WarpAnswerSeconds = 1.0 });
        Client a = Seed(rig);
        Client b = JoinAndLoad(rig, "Bob");
        a.AskWarp(10.0);
        rig.Until(() => b.WarpWantsAnswer, what: "Bob to be asked");
        rig.Until(() => rig.Server.Warp.Phase == Wire.WarpPhase.None, seconds: 5.0, what: "the warp to run out");
        Assert.Contains(rig.Server.Said, s => s.Contains("Alice's warp was cancelled: not everyone answered (Bob did not)"));
    }

    /// <summary>A climb is one line where it stops, not a line a step.</summary>
    [Fact]
    public void AClimbIsSaidOnce()
    {
        using Rig rig = new();
        // A server up for a while, as every real one is: a climb's first step is not said alone
        // because nothing has been said since the clock started.
        rig.Skip(40.0, real: 0.0);
        Client a = Seed(rig);
        Client b = JoinAndLoad(rig, "Bob");
        a.AskWarp(50.0);
        rig.Until(() => b.WarpWantsAnswer, what: "Bob to be asked");
        b.VoteWarp(true);
        rig.Until(() => rig.Server.UniverseClock.Speed > 49.0, seconds: 20.0, what: "the warp to climb all the way");
        rig.For(1.0);
        Assert.Single(rig.Server.Said, s => s.Contains("the world rises"));
        Assert.Contains(rig.Server.Said, s => s.Contains("to 50x of 50x"));
    }
}
