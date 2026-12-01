using KSAMultiplayer.Server;
using Xunit;

namespace KSAMultiplayer.Tests;

/// <summary>
/// Who crews each craft, for every game's roster. KSA saves a seat by its kitten's name only where the
/// saving game's roster holds that kitten, and the save comes from whichever game was asked last: on
/// ksamp.gg a player crashed mid-burn and came back to his craft from another player's save, empty.
/// </summary>
public class CrewTests
{
    private static readonly byte[] Entry = Blob.Gzip("<Kitten Name=\"Jelet\" Character=\"HunterKitten\" AssignedVehicleId=\"v1\" />"u8.ToArray());

    private static CrewList.Kitten Aboard(string kitten, string craft, short seat = 0, byte[]? entry = null) =>
        new(kitten, craft, craft.Length > 0 ? seat : CrewList.NoSeat, "", 0, entry ?? Entry);

    private static Client Flying(Rig rig, Client c, string craft)
    {
        c.Claim(craft, controlling: true, made: true);
        rig.Until(() => rig.Server.OwnerOf(craft) == c.Id, what: $"{craft} to be claimed");
        return c;
    }

    [Fact]
    public void TheListSurvivesTheWire()
    {
        CrewList.Kitten[] kittens = [Aboard("Jelet", "v1", 1) with { By = "Aron", Stamp = 7 }, Aboard("Gigan", "")];
        CrewList.Kitten[] back = CrewList.Decode(CrewList.Encode(kittens))!;
        Assert.Equal(2, back.Length);
        Assert.True(back[0].Says(kittens[0]) && back[0].By == "Aron" && back[0].Stamp == 7);
        Assert.Equal(CrewList.NoSeat, back[1].Seat);
        Assert.Null(CrewList.Decode(CrewList.Encode(kittens)[..^3]));
        Assert.Null(CrewList.Decode([9, 0, 0]));

        // One kitten too big to be a roster entry is left out, and the rest kept.
        byte[] huge = new byte[CrewList.EntryMostBytes + 1];
        Assert.Equal("Gigan", Assert.Single(CrewList.Decode(CrewList.Encode([Aboard("Jelet", "v1", entry: huge), Aboard("Gigan", "")]))!).Name);
    }

    [Fact]
    public void ACrewIsPassedToEveryOtherGameAndToOneJoiningLater()
    {
        using Rig rig = new();
        Client aron = Flying(rig, SaveTests.Seed(rig, "Aron"), "v1");
        Client sir = SaveTests.JoinAndLoad(rig, "SirAbgehoben");

        aron.SayCrews([Aboard("Jelet", "v1", 0), Aboard("Gigan", "v1", 1)]);
        rig.Until(() => sir.Crews.Count == 2, what: "the other game to hear who crews v1");
        CrewList.Kitten jelet = sir.Crews.First(k => k.Name == "Jelet");
        Assert.Equal(("v1", (short)0, "Aron"), (jelet.Craft, jelet.Seat, jelet.By));
        Assert.Empty(aron.Crews);
        Assert.Contains(rig.Server.Said, s => s.Contains("Aron's game says Jelet, Gigan are aboard v1"));

        // Somebody joining after is told with the world, which is also how a game back from a crash
        // learns its own crew when the world it loaded is another game's save.
        Client late = SaveTests.JoinAndLoad(rig, "Onyx");
        rig.Until(() => late.Crews.Count == 2, what: "a later game to hear who crews v1");
    }

    [Fact]
    public void AGameSaysOnlyTheCrewOfItsOwnCraft()
    {
        using Rig rig = new();
        Client aron = Flying(rig, SaveTests.Seed(rig, "Aron"), "v1");
        Client sir = SaveTests.JoinAndLoad(rig, "SirAbgehoben");
        aron.SayCrews([Aboard("Jelet", "v1")]);
        rig.Until(() => sir.Crews.Count == 1, what: "Aron's crew");

        // Aboard Aron's craft, or home from it while it is still Aron's: Aron's game says that.
        sir.SayCrews([Aboard("Jelet", "v1", 1), Aboard("Jelet", "")]);
        rig.Until(() => rig.Server.Said.Any(s => s.Contains("SirAbgehoben is over a limit") && s.Contains("not theirs")), what: "the refusal");
        Assert.Equal(("v1", "Aron"), (rig.Server.Crews.Kittens.Single().Craft, rig.Server.Crews.Kittens.Single().By));

        // Once the craft is gone, whoever has the kitten home may say so.
        aron.SayGone("v1");
        rig.Until(() => rig.Server.OwnerOf("v1") == 0, what: "v1 to go");
        sir.SayCrews([Aboard("Jelet", "")]);
        rig.Until(() => rig.Server.Crews.Kittens.Single().By == "SirAbgehoben", what: "the kitten home in another game");
        rig.Until(() => aron.Crews.Any(k => k.Name == "Jelet" && k.Craft == ""), what: "Aron's game to hear it");
    }

    [Fact]
    public void TheSameWordAgainIsPassedOnOnceAndANewerOneReplacesIt()
    {
        using Rig rig = new();
        Client aron = Flying(rig, SaveTests.Seed(rig, "Aron"), "v1");
        Client sir = SaveTests.JoinAndLoad(rig, "SirAbgehoben");

        aron.SayCrews([Aboard("Jelet", "v1")]);
        rig.Until(() => sir.Crews.Count == 1, what: "the first word");
        aron.SayCrews([Aboard("Jelet", "v1")]);
        rig.Skip(1.0);
        Assert.Single(sir.Crews);

        aron.SayCrews([Aboard("Jelet", "v1", 2)]);
        rig.Until(() => sir.Crews.Count == 2, what: "the newer word");
        Assert.Equal(2, sir.Crews.Last().Seat);
        Assert.True(sir.Crews.Last().Stamp > sir.Crews.First().Stamp);
    }

    [Fact]
    public void AWorldReplacedForgetsItsCrews()
    {
        KittenCrews crews = new();
        Assert.Single(crews.Take([Aboard("Jelet", "v1")], 1, "Aron", _ => 1, out int refused));
        Assert.Equal(0, refused);
        crews.Clear();
        Assert.Empty(crews.Kittens);
    }
}
