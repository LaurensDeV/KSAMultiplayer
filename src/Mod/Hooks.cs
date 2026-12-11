using System.Reflection;
using System.Reflection.Emit;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using HarmonyLib;
using KSA;

namespace KSAMultiplayer;

/// <summary>
/// Where this mod patches the game, all prefixes on public members:
///
/// <list type="bullet">
/// <item><see cref="Vehicle.PrepareWorker"/>, the one window in which a write to a craft's physics
/// state survives the frame: KSA double-buffers it, and anything written from a StarMap hook is
/// overwritten before it is read. Other players' craft are pulled to their states here.</item>
/// <item>Both of <see cref="Universe"/>'s <c>SetSimulationSpeed</c>, which every warp key, auto-warp
/// and the pause go through: while connected, the speed is the one that keeps the server's time.
/// <see cref="InputEvents.SimSpeedData.Apply"/> beside them, which is the only one of those that is
/// the player's own word, and so the only one put to the room.</item>
/// <item><see cref="Universe.DestroyVehicleFromEvent"/> and <see cref="PartFailureEvent.Apply"/>,
/// which are KSA's two ways to wreck a craft: another player's is wrecked by neither, however this
/// world's physics treats it, and goes only when its owner's game says it is gone. Both are needed
/// because a crash takes the second -- <c>PhysicsBubble</c> stands the first down in its favour
/// wherever a craft is touching terrain, ocean or another craft -- and because the second strips
/// parts off a craft that lives, which the first cannot express. Not
/// <c>Universe.DestroyVehicle</c>, which they share and which this mod needs
/// (see <see cref="BeforeDelete"/>).</item>
/// <item><see cref="DockingPort.Dock"/>, where KSA takes one craft into another at a docking port,
/// from two ports touching or from the port's own menu: refused where either is another player's,
/// and followed, where it is let, by saying gone the craft that went. And
/// <see cref="DockingPort.Undock"/>, refused on another player's craft.</item>
/// <item><see cref="Vehicle.AddVolumetricExhaustInstances"/> and
/// <see cref="Vehicle.UpdatePlumeTrailEmitters"/>, where the game turns a craft's engines into a
/// plume, an exhaust and a light: all three off a number only a physics step leaves behind, so
/// another player's craft is given that number here, in the one place that is read after the last
/// step and before the frame is drawn.</item>
/// <item>The setter of <see cref="Program.ControlledVehicle"/>, which clicking a craft, the map and
/// boarding all go through; <see cref="KittenEva.BoardVehicle"/>, since by the time control is handed
/// over the kitten is already inside; and <see cref="EVADoor.PerformEvaForSeat"/>: a craft another
/// player flies is theirs to fly, and nobody else takes it, climbs into it or empties it.</item>
/// <item>The constructor of <see cref="WelcomePopup"/>, after, and <see cref="Popup.DrawAll"/>: the
/// Multiplayer window comes before KSA's configuration and its welcome.</item>
/// <item><see cref="Universe.SetupRenderData"/>, the last moment the ground at a launch site can be
/// levelled and still be the ground every reader of it sees, and
/// <c>GroundClutterPlacementData.PopulateLaunchPadExclusionZones</c>, in place of KSA's, which keeps
/// grass and rocks off whole launch complexes rather than off six single pads. <see cref="Pads"/> says
/// why.</item>
/// <item><see cref="UncompressedSave.Load"/>, which the save window, the terminal and every tool
/// load a save through, and <see cref="GameSaves.Toggle"/>, which opens that window: in a server a
/// save of this machine's is not loaded, and the window asked for is the server's own saves, for
/// an admin (<see cref="ServerSaves"/>).</item>
/// </list>
///
/// <para>Nothing in any of them may throw: they run inside KSA's own loop.</para>
/// </summary>
internal static class Hooks
{
    private const string HarmonyId = "com.ksamultiplayer";

    private static Harmony? _harmony;

    // Each hook's faults, counted. Only the first across every hook used to be written, so a
    // second hook failing all evening said nothing at all.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> Complaints = new();

    /// <summary>
    /// What has to be in place before KSA's configuration at start, which comes before every other
    /// hook StarMap offers: <see cref="Popup.DrawAll"/>, so the Multiplayer window is drawn in its
    /// place. DrawAll and not <c>SelectSystem.DrawUi</c>, which is three lines and as likely to be
    /// inlined into its frame as Celestial.GetLocation was into the editor.
    /// </summary>
    public static void InstallEarly()
    {
        try
        {
            _harmony ??= new Harmony(HarmonyId);
            Patch(AccessTools.Method(typeof(Popup), nameof(Popup.DrawAll)), nameof(BeforePopups),
                  "the Multiplayer window does not come before KSA's configuration at start");
            // These four belong here and not in Install, which KSA reaches only once every mod is
            // loaded -- long after its configuration has been shown and dismissed. Registered there,
            // they bound to the right methods and never ran, and the configuration let a player
            // change what the server had already settled with no way back out of it.
            Patch(AccessTools.Method(typeof(ConfigOnStartPopup), "OnDrawUi"), nameof(BeforeConfiguration),
                  "the server's system and game type can be changed in KSA's configuration and then refused");
            PatchAfter(AccessTools.Method(typeof(ImGuiHelper), nameof(ImGuiHelper.BeginRegion),
                                          [typeof(ImString), typeof(ImGuiTreeNodeFlags), typeof(float)]),
                       nameof(AfterBeginRegion),
                  "the server's system and game type can be changed in KSA's configuration and then refused");
            Patch(AccessTools.Method(typeof(ImGuiHelper), nameof(ImGuiHelper.EndRegion)), nameof(BeforeEndRegion),
                  "the server's system and game type can be changed in KSA's configuration and then refused");
            PatchAfter(AccessTools.Method(typeof(ConfigOnStartPopup), "OnDrawUi"), nameof(AfterConfiguration),
                  "there is no way back out of KSA's configuration once this mod has handed it over");
            PatchAfter(AccessTools.Method(typeof(ConsoleStyle), nameof(ConsoleStyle.BeginFooter)), nameof(AfterBeginFooter),
                  "there is no way back out of KSA's configuration once this mod has handed it over");
            // Also here, and for the same reason the four above are: by the time every mod is loaded
            // KSA has read the terrain into the planets' render data and there is no second chance
            // at it. This one is earlier still -- see Pads.Level.
            Patch(AccessTools.Method(typeof(Universe), nameof(Universe.SetupRenderData)), nameof(BeforeRenderData),
                  "the extra launchpads stand out on the slope at the edge of the site's levelled ground");
            Patch(AccessTools.Method(typeof(GroundClutterPlacementData), "PopulateLaunchPadExclusionZones"),
                  nameof(InsteadOfExclusionZones),
                  "the game ends as it starts, on KSA counting the extra launchpads as launch sites");
        }
        catch (Exception e)
        {
            Log.Error("could not patch the game's start", e);
        }
    }

    // False leaves KSA's popups undrawn this frame: the configuration, which the window stands in for.
    // Every popup's footer begins here, so the window being drawn is what says whether this is the
    // one to put a way out in.
    private static void AfterBeginFooter()
    {
        try
        {
            Panel.ConfigurationFooter();
        }
        catch (Exception e)
        {
            Complain("drawing a way back out of KSA's configuration", e);
        }
    }

    private static void AfterConfiguration()
    {
        try
        {
            Panel.ConfigurationDrawing(false);
        }
        catch (Exception e)
        {
            Complain("letting go of KSA's configuration", e);
        }
    }

    private static void BeforeConfiguration()
    {
        try
        {
            Panel.ConfigurationDrawing(true);
            Panel.StartOfConfiguration();
        }
        catch (Exception e)
        {
            Complain("counting KSA's configuration from the top", e);
        }
    }

    // __result is false for a region the player has collapsed, which KSA then does not end.
    private static void AfterBeginRegion(bool __result)
    {
        try
        {
            Panel.RegionBegun(__result);
        }
        catch (Exception e)
        {
            Complain("holding the server's choices still", e);
        }
    }

    private static void BeforeEndRegion()
    {
        try
        {
            Panel.RegionEnding();
        }
        catch (Exception e)
        {
            Complain("letting go of the server's choices", e);
        }
    }

    private static void AfterProgramMenus()
    {
        try
        {
            Panel.DrawMenuBarStatus();
        }
        catch (Exception e)
        {
            Complain("saying in the menu bar that this game is joined", e);
        }
    }

    private static void BeforeKill(KittenRosterEntryData __instance, KittenDeathCause cause)
    {
        try
        {
            // Kill does nothing to a kitten already dead, and says nothing here either.
            if (!__instance.Kia) Sync.KittenDied(__instance, cause);
        }
        catch (Exception e)
        {
            Complain("telling the server a kitten died", e);
        }
    }

    private static void AfterMemorialRow(KittenRosterEntryData kitten, bool memorial)
    {
        try
        {
            if (memorial) Panel.DrawLostBy(kitten);
        }
        catch (Exception e)
        {
            Complain("saying on the memorial whose game a kitten died in", e);
        }
    }

    private static bool BeforePopups()
    {
        // The only hook of this mod's that runs while the start window is up, so the only place the
        // bridge can be served there: StarMap's frame hook does not exist until AllModsLoaded, which
        // is after KSA's configuration at start. Before the window rather than after, so a command
        // that puts it away is obeyed on the frame it arrives rather than the frame after.
        try
        {
            Bridge.ServeStartWindow();
        }
        catch (Exception e)
        {
            Complain("serving the bridge at the start window", e);
        }
        try
        {
            return !Panel.InsteadOfConfiguration();
        }
        catch (Exception e)
        {
            Complain("drawing the Multiplayer window at start", e);
            return true;
        }
    }

    public static void Install()
    {
        try
        {
            // Already made when the start window asked for its patches before KSA was up.
            _harmony ??= new Harmony(HarmonyId);
            // Last of whatever is patching these three, because each is a write another mod may also
            // be making and this one has to be the word that stands: a craft somebody else is flying
            // goes where its owner says, and the clock is the server's. Harmony runs a lower priority
            // later. Nothing here returns false, so another mod's prefix still runs either way.
            Patch(typeof(Vehicle).GetMethod(nameof(Vehicle.PrepareWorker), [typeof(SimStep)]), nameof(BeforePrepareWorker),
                  "other players' craft cannot be moved in physics", Priority.Last);
            Patch(AccessTools.Method(typeof(Universe), nameof(Universe.SetSimulationSpeed), [typeof(double), typeof(bool)]), nameof(BeforeSpeed),
                  "time warp is put back a frame late", Priority.Last);
            Patch(AccessTools.Method(typeof(Universe), nameof(Universe.SetSimulationSpeed), [typeof(SimSpeed)]), nameof(BeforeNamedSpeed),
                  "time warp is put back a frame late", Priority.Last);
            // Where a speed the player themselves asked for comes from, and the only place one does:
            // a pick from KSA's own simulation-speed menu, or its console's speed command.
            Patch(AccessTools.Method(typeof(InputEvents.SimSpeedData), nameof(InputEvents.SimSpeedData.Apply)),
                  nameof(BeforePlayerSpeed),
                  "a speed another mod sets is put to the room as though this player had asked for it");
            Patch(AccessTools.Method(typeof(Universe), nameof(Universe.IncreaseSimulationSpeed)), nameof(BeforeFaster),
                  "a warp key steps from this world's speed rather than the shared one");
            Patch(AccessTools.Method(typeof(Universe), nameof(Universe.DecreaseSimulationSpeed)), nameof(BeforeSlower),
                  "a warp key steps from this world's speed rather than the shared one");
            Patch(AccessTools.Method(typeof(Universe), nameof(Universe.ResetSimulationSpeed)), nameof(BeforeNormalSpeed),
                  "the key for normal speed steps from this world's speed rather than the shared one");
            // KSA leaves this empty inside its own menu bar for a mod to draw in. Whether this game is
            // in a shared world, and which one, belongs where a player can see it without opening
            // anything.
            PatchAfter(AccessTools.Method(typeof(Program), nameof(Program.DrawProgramMenusHook)), nameof(AfterProgramMenus),
                  "there is nothing in KSA's menu bar to say this game is in a shared world");
            Patch(AccessTools.Method(typeof(Universe), nameof(Universe.DestroyVehicleFromEvent)), nameof(BeforeDestroy),
                  "another player's craft can be wrecked in this world alone");
            // TEMPORARY: KSA transfer planner workaround -- remove these four patches when KSA is fixed (see the banner in Planner.cs).
            // Every way a craft leaves the lookup, or moves in it.
            Patch(AccessTools.Method(typeof(CelestialSystem), nameof(CelestialSystem.Deregister), [typeof(Astronomical)]), nameof(BeforeDeregister),
                  "a craft taken away with the transfer planner open ends the game");
            PatchFinally(AccessTools.Method(typeof(CelestialSystem), nameof(CelestialSystem.Deregister), [typeof(Astronomical)]), nameof(AfterLookupChanged),
                  "a craft taken away with the transfer planner open ends the game");
            Patch(AccessTools.Method(typeof(CelestialSystem), nameof(CelestialSystem.DestroyAllVehicles)), nameof(BeforeDestroyAll),
                  "a world loaded with the transfer planner open can end the game");
            Patch(AccessTools.Method(typeof(CelestialSystem), nameof(CelestialSystem.Rename)), nameof(BeforeRename),
                  "a craft renamed with the transfer planner open can end the game");
            PatchFinally(AccessTools.Method(typeof(CelestialSystem), nameof(CelestialSystem.Rename)), nameof(AfterLookupChanged),
                  "a craft renamed with the transfer planner open can end the game");
            // A workaround for a bug in KSA: see AfterPowerForecast.
            PatchFinally(AccessTools.Method(typeof(PowerForecast), nameof(PowerForecast.Compute), [typeof(PartTree), typeof(Part)]), nameof(AfterPowerForecast),
                  "a craft whose battery list KSA has let go stale ends the game every frame it is drawn");
            Patch(AccessTools.Method(typeof(PartFailureEvent), nameof(PartFailureEvent.Apply)), nameof(BeforePartFailure),
                  "another player's craft can have its parts blown off in this world alone");
            Patch(AccessTools.Method(typeof(DockingPort), nameof(DockingPort.Dock)), nameof(BeforeDocking),
                  "a craft can dock with another player's in this world alone");
            PatchAfter(AccessTools.Method(typeof(DockingPort), nameof(DockingPort.Dock)), nameof(AfterDocking),
                  "a craft nobody flies that is docked with stays behind in every other world");
            Patch(AccessTools.Method(typeof(DockingPort), nameof(DockingPort.Undock)), nameof(BeforeUndocking),
                  "another player's craft can be undocked in this world alone");
            PatchAfter(AccessTools.Method(typeof(DockingPort), nameof(DockingPort.Undock)), nameof(AfterUndocking),
                  "a player who undocks goes on flying a craft that was another player's before it docked");
            Patch(AccessTools.Method(typeof(InputEvents.VehicleDestroyData), nameof(InputEvents.VehicleDestroyData.Apply)),
                  nameof(BeforeDelete),
                  "another player's craft can be deleted from the universe manifest in this world alone");
            Patch(AccessTools.Method(typeof(Vehicle), nameof(Vehicle.Recover)), nameof(BeforeRecover),
                  "recovering a protected craft sends its crew home and leaves the craft standing empty");
            PadlockTheManifest();
            // A workaround for a bug in KSA: see DebrisDespiteTheOverride.
            DebrisDespiteTheOverride();
            Patch(AccessTools.Method(typeof(Program), nameof(Program.RefreshVehiclesInFrame)), nameof(BeforeRefreshVehicles),
                  "another player's craft is built while KSA is stepping the world, which fails its physics");
            Patch(AccessTools.Method(typeof(Universe), nameof(Universe.DeserializeSave)), nameof(BeforeDeserializeSave),
                  "a save loaded in this game would have every craft in it claimed and sent to everybody");
            Patch(AccessTools.Method(typeof(UncompressedSave), nameof(UncompressedSave.Load)), nameof(BeforeLoadSave),
                  "a player in a server can load a save of their own, and leaves the shared world by doing it");
            Patch(AccessTools.Method(typeof(GameSaves), nameof(GameSaves.Toggle)), nameof(BeforeSavesWindow),
                  "KSA's own save window opens for a frame in a server before the server's takes its place");
            PatchAfter(AccessTools.Method(typeof(Program), nameof(Program.OnGameLoaded)), nameof(AfterGameLoaded),
                  "a world from the server with no craft in it never finishes loading");
            PatchAfter(AccessTools.Method(typeof(VehicleEditor), "SetLocations"), nameof(AfterSetLocations),
                  "the editor offers this mod's extra launchpads as places to launch from");
            PatchAfter(AccessTools.Method(typeof(VehicleLaunchMenu), "SetLocations"), nameof(AfterLaunchMenuLocations),
                  "launching a vehicle already built offers this mod's extra launchpads");
            PatchAfter(AccessTools.Method(typeof(ConfigOnStartPopup), "SetLocations"), nameof(AfterStartLocations),
                  "starting a game offers this mod's extra launchpads");
            Patch(AccessTools.Method(typeof(VehicleEditor), nameof(VehicleEditor.RequestExit)), nameof(BeforeRequestExit),
                  "a launch onto a full site is refused only after the editor has asked about unsaved work");
            Patch(AccessTools.Method(typeof(VehicleEditor), "FinalizeExit"), nameof(BeforeFinalizeExit),
                  "a craft is launched onto a pad somebody is already standing on");
            Patch(AccessTools.Method(typeof(VehicleEditor), nameof(VehicleEditor.Dispose)), nameof(BeforeEditorDispose),
                  "a craft launched from the editor goes to the pad the site was given, taken or not");
            PatchAfter(AccessTools.Method(typeof(VehicleEditor), nameof(VehicleEditor.Dispose)), nameof(AfterEditorDispose),
                  "every location lookup after the editor closes is answered with a launchpad");
            Patch(AccessTools.Method(typeof(Celestial), nameof(Celestial.GetLocation), [typeof(string)]), nameof(BeforeGetLocation),
                  "a craft launched from the editor goes to the pad the site was given, taken or not");
            Patch(AccessTools.Method(typeof(Vehicle), nameof(Vehicle.GetInitialKinematicStateForLocation)), nameof(BeforeInitialState),
                  "a craft launched from the editor goes to the pad the site was given, taken or not");
            Patch(AccessTools.Method(typeof(VehicleLaunchMenu), "LaunchVehicle"), nameof(BeforeMenuLaunch),
                  "a vehicle launched from the launch menu stacks onto a pad somebody is standing on");
            PatchAfter(AccessTools.Method(typeof(VehicleLaunchMenu), "LaunchVehicle"), nameof(AfterMenuLaunch),
                  "every location lookup after the launch menu is answered with a launchpad");
            PatchAfter(AccessTools.Method(typeof(VehicleEditingSpace), nameof(VehicleEditingSpace.GenerateNewVehicleId)),
                  nameof(AfterNewVehicleId),
                  "two games in one world launch craft under the same name");
            // The constructor and not Create, which is one line and as likely to be inlined into
            // the loading as Celestial.GetLocation was into the editor.
            PatchAfter(AccessTools.Constructor(typeof(WelcomePopup)), nameof(AfterWelcome),
                  "KSA's welcome is shown over the multiplayer window when the game starts");
            Patch(AccessTools.PropertySetter(typeof(Program), nameof(Program.ControlledVehicle)), nameof(BeforeControl),
                  "another player's craft can be taken over here");
            // Both, since a kitten's keys never reach the craft's.
            Patch(AccessTools.Method(typeof(Vehicle), nameof(Vehicle.OnKey)), nameof(BeforeVehicleKey),
                  "keys pressed while watching another player's craft fly this player's own, off screen");
            Patch(AccessTools.Method(typeof(KittenEva), nameof(KittenEva.OnKey)), nameof(BeforeVehicleKey),
                  "keys pressed while watching another player's craft walk this player's kitten, off screen");
            Hud.Install(_harmony!);
            Patch(AccessTools.Method(typeof(Program), "UpdateGauges"), nameof(BeforeGauges),
                  "the gauges show this player's own craft while they watch another player's");
            Patch(AccessTools.Method(typeof(NavBallRenderer), nameof(NavBallRenderer.GetNavBallTransform), [typeof(Vehicle)]), nameof(BeforeNavBall),
                  "the navball shows this player's own craft while they watch another player's");
            Patch(AccessTools.Method(typeof(NavBallRenderer), nameof(NavBallRenderer.GetNavBallMarkers), [typeof(Vehicle)]), nameof(BeforeNavBall),
                  "the navball's markers show this player's own craft while they watch another player's");
            Patch(AccessTools.Method(typeof(KittenEva), nameof(KittenEva.BoardVehicle), [typeof(Vehicle), typeof(EVADoor)]), nameof(BeforeBoard),
                  "a kitten can climb into another player's craft");
            // KSA dropping out of warp for a craft low on power or a crew low on what it lives on, which
            // the held speed undoes a frame later: put to the server, whose settings stop the room's
            // warp for it or not. Each alert's own method, since the speed write that follows says why.
            foreach ((string method, string before) in (ReadOnlySpan<(string, string)>)[
                ("UpdateControl", nameof(BeforePowerAlert)), ("UpdateProbePowerWarning", nameof(BeforePowerAlert)),
                ("RaiseLifeSupportAlert", nameof(BeforeLifeAlert)), ("CreditCondition", nameof(BeforeLifeAlert))])
            {
                Patch(AccessTools.Method(typeof(Vehicle), method), before, "a craft low on power or supplies goes on warping in a shared world");
                PatchFinally(AccessTools.Method(typeof(Vehicle), method), nameof(AfterAlert), "a craft low on power or supplies goes on warping in a shared world");
            }
            // TEMPORARY: KSA boarding workaround -- remove these three patches when KSA is fixed (see the banner above BeforeAddCrew).
            Patch(AccessTools.Method(typeof(KittenEva), nameof(KittenEva.BoardVehicle), [typeof(Vehicle), typeof(EVADoor)]), nameof(BeforeBoardRememberSeat),
                  "a kitten boarding a station's second capsule of a kind is seated in the first");
            PatchFinally(AccessTools.Method(typeof(KittenEva), nameof(KittenEva.BoardVehicle), [typeof(Vehicle), typeof(EVADoor)]), nameof(AfterBoard),
                  "a kitten boarding a station's second capsule of a kind is seated in the first");
            Patch(AccessTools.Method(typeof(Vehicle), nameof(Vehicle.AddCrew), [typeof(KeyHash), typeof(string), typeof(string)]), nameof(BeforeAddCrew),
                  "a kitten boarding a station's second capsule of a kind is seated in the first");
            // The hatch's own button, so a craft that is somebody else's does not offer a way out of
            // it that will be refused: an offer nobody can take is worse than no offer.
            Patch(AccessTools.Method(typeof(EVADoor), nameof(EVADoor.ShowContextMenu), [typeof(Vehicle)]), nameof(BeforeHatchMenu),
                  "a hatch of another player's craft offers a way out that is then refused");
            Patch(AccessTools.Method(typeof(EVADoor), nameof(EVADoor.PerformEvaForSeat), [typeof(Vehicle), typeof(IVASeat)]), nameof(BeforeEva),
                  "a kitten can be let out of another player's craft");
            // Where every way out meets: the hatch's own EVA button fills the spawn buffer itself
            // rather than going through PerformEvaForSeat, and this is what drains it.
            Patch(AccessTools.Method(typeof(EVADoor), nameof(EVADoor.SpawnEva),
                                     [typeof(Vehicle), typeof(IVASeat), typeof(KittenRosterEntryData), typeof(Camera)]), nameof(BeforeSpawnEva),
                  "a kitten can be let out of another player's craft by its hatch");
            // Where every death meets, whatever it was: a wreck, a craft abandoned or deleted, an
            // empty tank, a dose. Before it, while the kitten is still assigned to what it was in.
            Patch(AccessTools.Method(typeof(KittenRosterEntryData), nameof(KittenRosterEntryData.Kill)), nameof(BeforeKill),
                  "the memorial names nobody for a kitten that dies in this game");
            // Private, in a private class, and named by string: the one row of the roster's
            // Memorial tab, whose last cell is the cause of death.
            PatchAfter(AccessTools.Method(AccessTools.Inner(typeof(KittenRosterWindow), "Window"), "DrawPastCrewRow"), nameof(AfterMemorialRow),
                       "the memorial does not say whose game a kitten died in");
            // Two of the three passes the engine visuals are drawn in, since nothing between them
            // touches the state again and either one alone leaves the others with nothing to draw.
            Patch(AccessTools.Method(typeof(Vehicle), nameof(Vehicle.AddVolumetricExhaustInstances),
                                     [typeof(Camera), typeof(VolumetricExhaustRenderer), typeof(double)]), nameof(BeforeExhaust),
                  "other players' engines are not seen firing");
            Patch(AccessTools.Method(typeof(Vehicle), nameof(Vehicle.UpdatePlumeTrailEmitters),
                                     [typeof(VolumetricTrailRenderer)]), nameof(BeforePlumeTrail),
                  "other players' engine plumes are not seen");
            // Private, and named by string: see BeforeFlightComputer.
            Patch(AccessTools.Method(typeof(PhysicsBubble), "RunFlightComputer", [typeof(VehicleUpdateState)]), nameof(BeforeFlightComputer),
                  "another player's craft burns its RCS propellant in every game near it");
            PatchFinally(AccessTools.Method(typeof(PhysicsBubble), "RunFlightComputer", [typeof(VehicleUpdateState)]), nameof(AfterFlightComputer),
                  "another player's craft burns its RCS propellant in every game near it");
        }
        catch (Exception e)
        {
            Log.Error("could not patch the game", e);
        }
    }

    // ---------------------------------------------------------------- another player's RCS, held off
    //
    // KSA runs the flight computer of every craft in a physics bubble, not only the one its player
    // flies. A copy of another player's craft carries the RCS switch and the attitude hold its
    // definition was sent with, and a hold of RATE fires its own thrusters against every turn the
    // pull puts into it, for as long as the owner's craft turns any way but the one it holds. Its
    // owner's craft burns none of that. What this game saves is the copy, tanks and all, and the
    // world a server keeps is whichever game it last asked.
    //
    // So the flight computer of a craft pulled here for another player runs with RCS off. It still
    // runs, so every thruster is commanded to nothing rather than left lit from before the craft
    // was handed on. RCS is put back when the run ends, so the craft is saved, and given to this
    // player, with the switch it came with.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Vehicle, object> _pulledHere = new();

    private static readonly object Pulled = new();

    [ThreadStatic] private static FlightComputer? _rcsHeldOff;

    /// <summary>Whether the next physics step of this craft runs its flight computer with RCS off. Main thread.</summary>
    public static void HoldRcsOff(Vehicle v, bool off)
    {
        if (off) _pulledHere.AddOrUpdate(v, Pulled);
        else _pulledHere.Remove(v);
    }

    private static void BeforeFlightComputer(VehicleUpdateState vehicleState)
    {
        if (!_pulledHere.TryGetValue(vehicleState.ReadOnlyVehicle, out _)) return;
        FlightComputer fc = vehicleState.FlightComputer;
        if (fc.RCSMode != FlightComputerRCSMode.Enabled) return;
        fc.RCSMode = FlightComputerRCSMode.Disabled;
        _rcsHeldOff = fc;
    }

    // A finalizer, so a run that throws still hands the craft back its owner's switch.
    private static void AfterFlightComputer()
    {
        if (_rcsHeldOff is not { } fc) return;
        fc.RCSMode = FlightComputerRCSMode.Enabled;
        _rcsHeldOff = null;
    }

    /// <summary>
    /// KSA's welcome, put away before it is drawn while the player chooses between a server and
    /// playing alone. A popup goes in KSA's list as it is made and leaves it once inactive, before
    /// the list is next drawn. A player who plays alone is given it then (<see cref="Panel"/>).
    /// </summary>
    private static void AfterWelcome(WelcomePopup __instance)
    {
        try
        {
            // Started by the bridge, so there is nobody to press OKAY on it -- now or in the few
            // seconds' time when KSA makes another while the world loads.
            if (Panel.WelcomeUnwanted)
            {
                __instance.Active = false;
                return;
            }
            if (!Panel.Starting) return;
            __instance.Active = false;
            Panel.WelcomeHeld = true;
        }
        catch (Exception e)
        {
            Complain("holding KSA's welcome", e);
        }
    }

    /// <summary>
    /// Before KSA builds the planets' render data, which is the last moment the ground at a launch
    /// site can be levelled and still be the ground every reader of it sees: <see cref="Pads.Level"/>
    /// says why. The pads are laid out here as well as on the frame, early enough that KSA knows of
    /// them when it decides which ground to keep clear of grass and rocks: it decides that while the
    /// world is still loading, so on the frame they were never in the list it walked.
    /// </summary>
    private static void BeforeRenderData()
    {
        try
        {
            Pads.LayOut();
            Pads.Level();
        }
        catch (Exception e)
        {
            Complain("levelling the ground at the launch sites", e);
        }
    }

    private static readonly FieldInfo? ClutterBody =
        AccessTools.Field(typeof(GroundClutterPlacementData), "_celestial");

    /// <summary>
    /// The six circles of ground KSA keeps clear of grass and rocks, spent on whole launch
    /// complexes rather than on six single pads: <see cref="Pads.Clearings"/> says why one does for
    /// eight. In place of KSA's own, which throws on a seventh pad in a body's list and so ends the
    /// game while it builds its first renderer; a failure here leaves no circles rather than that.
    /// </summary>
    private static bool InsteadOfExclusionZones(GroundClutterPlacementData __instance,
                                                ref GroundClutterGpuResources.ExclusionZoneArray __0)
    {
        int i = 0;
        try
        {
            if (ClutterBody?.GetValue(__instance) is not Celestial celestial) return false;
            foreach ((double3 where, double angle) in Pads.Clearings(celestial))
            {
                if (i >= ClutterCubeCellGrid.MAX_LAUNCH_PAD_EXCLUSION_ZONES) break;
                __0[i++] = new float4(float3.Pack(where), (float)angle);
            }
        }
        catch (Exception e)
        {
            Complain("keeping ground clutter off the extra launchpads", e);
        }
        finally
        {
            for (; i < ClutterCubeCellGrid.MAX_LAUNCH_PAD_EXCLUSION_ZONES; i++) __0[i] = float4.Zero;
        }
        return false;
    }

    // A workaround for a bug in KSA 2026.11.16.5901, to come out when KSA fixes it: the manifest
    // calls a craft debris by its own flag, and Clear Debris by PartFailure.IsExpendable, which
    // also asks for no control module, so the two disagree.
    // KSA's debug "Override Is Controllable" makes every craft count as having a control module,
    // and Clear Debris takes only craft without one: ticked, the manifest listed a page of debris
    // under a greyed-out button saying there was none. The menu bar's count for the button and the
    // count the button's confirmation clears by are both made by this mod's instead, which is
    // KSA's own while the override is off. The call is swapped where it is made, since the count
    // is six lines and as likely to be inlined into both as Celestial.GetLocation was into the
    // editor; and the override is not set aside around them, since the physics worker reads it
    // while the menu is drawn.
    private static void DebrisDespiteTheOverride()
    {
        const string otherwise = "Clear Debris finds no debris while KSA's \"Override Is Controllable\" is on";
        if (AccessTools.Inner(typeof(UniverseManifest), "Window") is not { } window
            || AccessTools.Method(window, "DrawMenuBar") is not { } menu
            || AccessTools.Method(window, "ClearDebris") is not { } clear
            || AccessTools.Method(window, "CollectDebris") is not { } collect
            || AccessTools.Field(window, "Debris")?.GetValue(null) is not List<Vehicle> list)
        {
            Log.Warn($"KSA has moved the universe manifest's Clear Debris: {otherwise}");
            return;
        }
        (_manifestDebris, _manifestCollect) = (list, collect);
        HarmonyMethod swap = new(typeof(Hooks).GetMethod(nameof(SwapTheDebrisCount), BindingFlags.NonPublic | BindingFlags.Static)!);
        foreach (MethodInfo target in new[] { menu, clear })
        {
            try
            {
                _harmony!.Patch(target, transpiler: swap);
            }
            catch (Exception e)
            {
                Log.Error($"could not patch the universe manifest's {target.Name}: {otherwise}", e);
            }
        }
    }

    private static List<Vehicle>? _manifestDebris;
    private static MethodInfo? _manifestCollect;

    private static IEnumerable<CodeInstruction> SwapTheDebrisCount(IEnumerable<CodeInstruction> code)
    {
        MethodInfo ours = AccessTools.Method(typeof(Hooks), nameof(CountTheDebris));
        foreach (CodeInstruction i in code)
        {
            if (_manifestCollect is not null && i.Calls(_manifestCollect)) i.operand = ours;
            yield return i;
        }
    }

    // In the manifest's own list, which is what its Clear Debris goes on to take away.
    private static int CountTheDebris()
    {
        if (_manifestDebris is not { } into) return 0;
        into.Clear();
        try
        {
            World.CollectDebris(into);
        }
        catch (Exception e)
        {
            Complain("counting the debris", e);
        }
        return into.Count;
    }

    // A prefix on the manifest's row would come before the row is begun, and a postfix after every
    // row under it: the padlock goes in as a call put just ahead of the row's name.
    private static void PadlockTheManifest()
    {
        const string otherwise = "the universe manifest shows no padlocks, and protecting a craft is the chat's protect alone";
        if (AccessTools.Inner(typeof(UniverseManifest), "Window") is not { } window
            || AccessTools.Method(window, "Draw", [typeof(Astronomical)]) is not { } row)
        {
            Log.Warn($"KSA has moved the universe manifest's rows: {otherwise}");
            return;
        }
        try
        {
            _harmony!.Patch(row, transpiler: new HarmonyMethod(typeof(Hooks).GetMethod(nameof(PadlockBeforeName), BindingFlags.NonPublic | BindingFlags.Static)!));
        }
        catch (Exception e)
        {
            Log.Error($"could not patch the universe manifest's rows: {otherwise}", e);
        }
    }

    // The name is the only item on the row put down sharing its place, which is why the padlock
    // goes ahead of it rather than of anything else: see ManifestLocks.
    private static IEnumerable<CodeInstruction> PadlockBeforeName(IEnumerable<CodeInstruction> code)
    {
        MethodInfo overlap = AccessTools.Method(typeof(ImGui), nameof(ImGui.SetNextItemAllowOverlap));
        MethodInfo padlock = AccessTools.Method(typeof(ManifestLocks), nameof(ManifestLocks.BeforeName));
        bool put = false;
        foreach (CodeInstruction i in code)
        {
            if (!put && i.Calls(overlap))
            {
                put = true;
                yield return new CodeInstruction(OpCodes.Ldarg_1).MoveLabelsFrom(i).MoveBlocksFrom(i);
                yield return new CodeInstruction(OpCodes.Call, padlock);
            }
            yield return i;
        }
        if (!put) Log.Warn("the universe manifest no longer draws its rows' names the way this mod looks for: it shows no padlocks");
    }

    private static void PatchAfter(MethodBase? target, string postfix, string otherwise)
    {
        if (target is null)
        {
            Log.Warn($"could not patch after a method KSA no longer has: {otherwise}");
            return;
        }
        try
        {
            _harmony!.Patch(target, postfix: new HarmonyMethod(typeof(Hooks).GetMethod(postfix, BindingFlags.NonPublic | BindingFlags.Static)!));
        }
        catch (Exception e)
        {
            // One at a time. A patch that threw here came out in Install's own catch instead, which
            // left every patch after it in the list unmade: one ambiguous overload took most of the
            // mod with it and the log said only that the game could not be patched.
            Log.Error($"could not patch after {target.DeclaringType?.Name}.{target.Name}: {otherwise}", e);
        }
    }

    private static void PatchFinally(MethodBase? target, string finalizer, string otherwise)
    {
        if (target is null)
        {
            Log.Warn($"could not patch a method KSA no longer has: {otherwise}");
            return;
        }
        try
        {
            _harmony!.Patch(target, finalizer: new HarmonyMethod(typeof(Hooks).GetMethod(finalizer, BindingFlags.NonPublic | BindingFlags.Static)!));
        }
        catch (Exception e)
        {
            Log.Error($"could not patch {target.DeclaringType?.Name}.{target.Name}: {otherwise}", e);
        }
    }

    private static void Patch(MethodInfo? target, string prefix, string otherwise, int priority = Priority.Normal)
    {
        if (target is null)
        {
            Log.Warn($"KSA has moved a method this mod patches: {otherwise}");
            return;
        }
        try
        {
            _harmony!.Patch(target, prefix: new HarmonyMethod(typeof(Hooks).GetMethod(prefix, BindingFlags.NonPublic | BindingFlags.Static)!)
            {
                priority = priority,
            });
        }
        catch (Exception e)
        {
            Log.Error($"could not patch {target.DeclaringType?.Name}.{target.Name}: {otherwise}", e);
        }
    }

    public static void Remove()
    {
        try { _harmony?.UnpatchAll(HarmonyId); }
        catch (Exception e) { Log.Warn($"could not remove the patches: {e.Message}"); }
        _harmony = null;
    }

    // Read, not written, in the same frame: this is the last word before the plume, the exhaust and
    // the light are all three drawn from it.
    private static void BeforeExhaust(Vehicle __instance) => ShowEngines(__instance);

    private static void BeforePlumeTrail(Vehicle __instance) => ShowEngines(__instance);

    private static void ShowEngines(Vehicle v)
    {
        try
        {
            Sync.ShowEngines(v);
        }
        catch (Exception e)
        {
            Complain("showing another player's engines", e);
        }
    }

    // The editor hands a new craft to the world as it closes, and looks its launch site up by name
    // to do it. While that is happening -- and only then -- a site's name is answered with whichever
    // of its pads is free, so a player who picked "CCSFS LC-39A" lands on one of the eight there.
    private static bool _launching;

    // Every way out of the editor that launches goes through RequestExit, the crewless confirmation
    // included, so one refusal here covers the lot. The player is told why by the panel, which draws
    // over the editor for as long as the site is full.
    private static bool BeforeRequestExit(VehicleEditor __instance, bool launchNewVehicle)
    {
        if (!launchNewVehicle) return true;
        if (Pads.Room(__instance)) return true;
        Log.Info("refused a launch: every pad at the chosen site is taken");
        return false;
    }

    // The one place a launch is actually settled. RequestExit is refused above so that a player is
    // told before the editor asks them about unsaved work, but the answer to that question comes
    // back here on its own, and a refusal that only covered RequestExit would let it straight past.
    private static bool BeforeFinalizeExit(VehicleEditor __instance, bool launchNewVehicle)
    {
        if (!launchNewVehicle) return true;
        if (Pads.Room(__instance)) return true;
        Log.Info("refused a launch at the last gate: every pad at the chosen site is taken");
        return false;
    }

    // Whether the editor is closing on a launch of something new, which is KSA's own condition for
    // making the craft: read before, because it is the field the craft is then put in.
    private static bool _launched;

    private static void BeforeEditorDispose(VehicleEditor __instance)
    {
        _launching = true;
        _launched = __instance.ExistingVehicle is null && __instance.LaunchNewVehicle;
        if (_launched) FreeTheLaunchName(__instance);
    }

    /// <summary>
    /// The name a craft leaves the editor under, moved off one something else has taken since the
    /// editor gave it out, or that the player typed.
    ///
    /// <para>KSA names a new craft when the editor opens and launches it under that name without
    /// looking again; only its launch menu looks again. In a shared world other players' craft keep
    /// arriving while the editor is open, and one under the same name makes the launch a duplicate
    /// KSA's lookup refuses: never simulated, a rocket that will not leave the pad, and recovering
    /// it takes the other craft's entry and the Sun's slot out of the lookup with it. The Universe
    /// Manifest then shows nothing, and the next vehicle editor opened crashes the game.</para>
    /// </summary>
    private static void FreeTheLaunchName(VehicleEditor editor)
    {
        try
        {
            string was = editor.EditingSpace.Id;
            if (string.IsNullOrEmpty(was) || !NameTaken(was)) return;
            string now = FreeName(was);
            editor.EditingSpace.Id = now;
            // Each kitten seated is held to the craft by name, and would be left aboard the one
            // that already had it.
            int crew = editor.EditingSpace.Parts is { } parts ? World.MoveCrew(parts, was, now) : 0;
            Sync.Noted($"launched as {now}: {was} was taken while the editor was open{(crew > 0 ? $", and its crew of {crew} went with it" : "")}");
        }
        catch (Exception e)
        {
            Complain("giving a launch a name nothing else has", e);
        }
    }

    // Here or in another player's world: the server would rename the second, but by then KSA has
    // refused it here.
    private static bool NameTaken(string name) => World.Taken(name) || Sync.SomebodyOwns(name);

    private static string FreeName(string was)
    {
        if (was.StartsWith("NewRocket_", StringComparison.Ordinal))
        {
            for (int n = 1; n <= 999; n++)
            {
                if (!NameTaken($"NewRocket_{n}")) return $"NewRocket_{n}";
            }
        }
        for (int n = 2; n <= 999; n++)
        {
            if (!NameTaken($"{was} ({n})")) return $"{was} ({n})";
        }
        return $"{was} ({Guid.NewGuid():N})";
    }

    // The other way a craft is launched: the menu for one already built, which places it the same
    // way the editor does and so wants the same pad chosen for it. Without this, everything sent up
    // from that menu went to the site's own pad however many craft were standing on it.
    //
    // Refused here where the site is full, as the editor's launch is refused in RequestExit. This is
    // the only gate: the menu asks about a crewless launch after the click and calls straight back
    // into this, so a refusal anywhere earlier would be walked past. KSA's own alert says why rather
    // than the panel, which is drawn over the editor and not over this menu, and a click is the
    // moment to answer a click.
    private static bool BeforeMenuLaunch(VehicleLaunchMenu __instance)
    {
        try
        {
            if (!Pads.Room(__instance))
            {
                string site = Pads.Chosen(__instance).Site;
                Log.Info($"refused a launch from the launch menu: every pad at {site} is taken");
                TimedAlert.CreateWarning($"Every pad at {site} has a craft on it: move or recover something, or pick another site.");
                return false;
            }
        }
        catch (Exception e)
        {
            Complain("telling the launch menu whether a pad is free", e);
        }
        _launching = true;
        return true;
    }

    private static void AfterMenuLaunch() => _launching = false;

    private static void AfterEditorDispose(VehicleEditor __instance)
    {
        _launching = false;
        if (!_launched) return;
        _launched = false;
        try
        {
            // The craft the editor just made, told to the session now rather than guessed at later:
            // KSA puts it in this field, and the session's own look at the world comes after this.
            if (__instance.ExistingVehicle is { } made) Sync.Made(made);
        }
        catch (Exception e)
        {
            Complain("taking the craft just launched as this game's own", e);
        }
    }

    /// <summary>
    /// The name KSA gives a craft in the editor, stepped past names other games have taken as well
    /// as this one's.
    ///
    /// <para>KSA steps N while <c>Universe.CurrentSystem</c> holds <c>NewRocket_N</c> -- this world
    /// only -- so two players building at once would both get <c>NewRocket_1</c>. This runs when the
    /// editor opens, not at the launch: <see cref="FreeTheLaunchName"/> looks again then, for a name
    /// taken while the editor was open.</para>
    /// </summary>
    private static void AfterNewVehicleId(ref string __result)
    {
        try
        {
            if (Sync.Now != Sync.Stage.Playing) return;
            for (int n = 1; n <= 999; n++)
            {
                string name = $"NewRocket_{n}";
                if (NameTaken(name)) continue;
                __result = name;
                return;
            }
        }
        catch (Exception e)
        {
            Complain("naming a craft the others have not taken", e);
        }
    }

    // Where a launched craft is actually put. Celestial.GetLocation is patched as well, but it is
    // one line -- return BodyTemplate.GetLocation(id) -- and the JIT inlines it into the editor's
    // exit, so the prefix on it never ran and every craft landed on the site's own pad. This one
    // builds orbits and is far too big to inline, and it is handed the very numbers that matter.
    private static void BeforeInitialState(Celestial celestial, ref double latitude, ref double longitude)
    {
        if (!_launching) return;
        try
        {
            if (Pads.FreeFor(celestial, latitude, longitude) is not { } free) return;
            double lat = free.Latitude.GetRadians() * 180.0 / Math.PI;
            double lon = free.Longitude.GetRadians() * 180.0 / Math.PI;
            if (Math.Abs(lat - latitude) < 1e-12 && Math.Abs(lon - longitude) < 1e-12) return;
            Log.Info($"launching from {free.Key} instead: the site's own pad is taken");
            (latitude, longitude) = (lat, lon);
        }
        catch (Exception e)
        {
            Complain("choosing a launchpad", e);
        }
    }

    private static bool BeforeGetLocation(Celestial __instance, string id, ref LocationReference? __result)
    {
        if (!_launching) return true;
        try
        {
            // Nothing free: left to KSA, which puts the craft on the site's own pad as it always
            // did. Refusing the launch is the editor's job and is not done here.
            if (Pads.Free(__instance, id) is not { } free) return true;
            __result = free;
            if (!string.Equals(free.Key, id, StringComparison.Ordinal)) Log.Info($"launching from {free.Key}: {id} is taken");
            return false;
        }
        catch (Exception e)
        {
            Complain("choosing a launchpad", e);
            return true;
        }
    }

    // The editor lists every landmark it can find as a place to launch from, so this mod's pads are
    // taken back out of the list it has just built. Out of its list, never out of the world: the
    // celestial's Locations are walked by ConstraintSim.UpdateLaunchPads on the physics worker, and
    // taking pads out of that and putting them back as the editor opened was a list modified under
    // that enumerator -- "Collection was modified", for every craft in the bubble, every time
    // somebody opened the VAB.
    private static void AfterSetLocations(VehicleEditor __instance) => Unlist(__instance);

    private static void AfterLaunchMenuLocations(VehicleLaunchMenu __instance) => Unlist(__instance);

    private static void AfterStartLocations(ConfigOnStartPopup __instance) => Unlist(__instance);

    private static void Unlist(object menu)
    {
        try
        {
            Pads.HideFromEditor(menu);
        }
        catch (Exception e)
        {
            Complain("keeping the extra launchpads out of a menu", e);
        }
    }

    /// <summary>
    /// The frame's quiet window: PrepareFrame has waited for last frame's solver jobs and has not
    /// queued the next, so nothing is walking the world's vehicles and a craft may be added to it.
    /// Every StarMap hook runs later than this, with the worker running, which is why the session
    /// asks for a craft there and it is built here.
    /// </summary>
    private static void BeforeRefreshVehicles()
    {
        try
        {
            // Here rather than in the frame hook, and before the session so a craft placed this
            // frame has every pad to stand on: laying them out adds to the celestial's own list of
            // locations, which ConstraintSim.ResolveLaunchPads walks on the solver from
            // PopulateBepuStatesFromKinematic -- the method in the crash logs. It runs once a
            // launch, so it was only ever a narrow window, but it is the same list that failed the
            // physics of every craft in the bubble when pads were taken out of it. Still here, and
            // not only in BeforeRenderData, for a system that becomes current without the planets'
            // render data being built for it.
            Pads.LayOut();
            Sync.Settle();
            World.WatchTheSun();
        }
        catch (Exception e)
        {
            // Thrown on into KSA's own frame, this would take the game down with it.
            Log.Error("putting another player's craft into this world", e);
        }
    }

    /// <summary>
    /// Before a world is deserialized into this game. KSA destroys every vehicle and builds new
    /// objects, so a session that carried on here would claim the whole save as craft of its own:
    /// see <see cref="Sync.WorldLoadedHere"/>, which leaves the shared world instead.
    ///
    /// <para>Patched rather than hooked at the save menu because a world is loaded from several
    /// places -- the menu, the bridge, a tool -- and this is the one they share.</para>
    /// </summary>
    /// <summary>
    /// After a save has finished going into this game: the other end of
    /// <see cref="BeforeDeserializeSave"/>, called by KSA one line after it, and the moment a world
    /// from the server is actually here.
    /// </summary>
    private static void AfterGameLoaded()
    {
        try
        {
            Sync.WorldHasLoaded();
        }
        catch (Exception e)
        {
            Log.Error("noting that the world has loaded", e);
        }
    }

    // False leaves the save unloaded. A save picked in a server is this machine's, into this game
    // alone: the player would be out of the shared world with a single click and no word of why.
    // Loading a world for everybody is the server's, asked of it by an admin; a player who wants
    // their own save disconnects first, which is one button and says what it does.
    private static bool BeforeLoadSave(GameSave __instance)
    {
        try
        {
            if (Sync.Now == Sync.Stage.Off || World.LoadAsked) return true;
            Log.Info($"refused to load the save '{__instance.Id}': this game is in a server");
            TimedAlert.CreateWarning(Sync.Trusted
                ? "You're connected to a server. Use SERVER SAVES to load one of its saves, or disconnect to load your own."
                : "You're connected to a server, where only trusted players and admins can load saves. Disconnect to load your own.");
            return false;
        }
        catch (Exception e)
        {
            Complain("deciding whether a save may be loaded in a server", e);
            return true;
        }
    }

    // False leaves KSA's save window as it was: in a server the key, the menu entry and the pause
    // menu's button all open the server's saves instead, for an admin.
    private static bool BeforeSavesWindow()
    {
        try
        {
            return !ServerSaves.Asked();
        }
        catch (Exception e)
        {
            Complain("opening the server's saves in place of KSA's", e);
            return true;
        }
    }

    private static void BeforeDeserializeSave()
    {
        try
        {
            Sync.WorldLoadedHere();
        }
        catch (Exception e)
        {
            Log.Error("leaving the shared world for a save loaded here", e);
        }
    }

    private static void BeforePrepareWorker(Vehicle __instance, SimStep simStep)
    {
        try
        {
            World.PointAsAsked(__instance);
            Sync.Physics(__instance, simStep.DeltaTime);
            HoldRcsOff(__instance, Sync.IsPuppet(__instance));
            // A key held as the camera moved away: its release goes nowhere now, and the engine
            // would stay at it. KSA clears the same when its own control is switched off.
            if (Unseen(__instance)) __instance.ClearHeldPlayerInput();
        }
        catch (Exception e)
        {
            Complain("moving another player's craft", e);
        }
    }

    // The speed stays the one that keeps the server's time: this game's clock is not its own to
    // change while it shares a world. A speed that is not that one is put to the other players
    // instead -- but only when the player asked for it, which is the narrow case and not the wide one.
    //
    // Everything writes this. KSA puts the speed to 1 when the editor closes, when the flight
    // computer finishes, when a space weather alert fires and when a craft is wrecked; it puts it to
    // 0 for every menu, and back again on the way out -- back to whatever this mod last wrote, which
    // is a nudge of a few per cent or, mid catch-up, several times speed. Other mods write it too: a
    // weapons mod holding the world down while a round is in the air writes it every frame of every
    // shot. Read as asks, those came back as this player asking the room to run at 1.08x for
    // closing a menu, or to slow down for firing a gun nobody else could see.
    //
    // So nothing is an ask unless it followed the player's own input event, which is the one path
    // that carries their word: InputEvents.SimSpeedData.Apply, where the pause and a bound speed
    // arrive. The warp keys do not come through here at all -- Increase, Decrease and Reset are
    // taken whole by Step -- so this is the pause, a speed bound to a key, and nothing else.
    private static void BeforeSpeed(ref double simulationSpeed, ref bool alert)
    {
        if (Held() is not { } held) return;
        if (_alerting.Count > 0 && simulationSpeed == 1.0)
        {
            (Wire.WarpStopFor kind, Vehicle craft) = _alerting.Peek();
            try
            {
                Sync.KsaStopsWarp(kind, craft, NewestWarning());
            }
            catch (Exception e)
            {
                Complain("telling the server KSA would stop the warp", e);
            }
        }
        if (Math.Abs(held - simulationSpeed) > 1e-9)
        {
            if (PlayersOwnWord()) Wanted(simulationSpeed);
            alert = false;
        }
        simulationSpeed = held;
    }

    // The alert being raised, innermost last: KSA's control check raises the probe power warning
    // from inside itself.
    private static readonly Stack<(Wire.WarpStopFor For, Vehicle Craft)> _alerting = new();

    private static void BeforePowerAlert(Vehicle __instance) => _alerting.Push((Wire.WarpStopFor.Power, __instance));

    private static void BeforeLifeAlert(Vehicle __instance) => _alerting.Push((Wire.WarpStopFor.LifeSupport, __instance));

    private static Exception? AfterAlert(Exception? __exception)
    {
        if (_alerting.Count > 0) _alerting.Pop();
        return __exception;
    }

    private static readonly FieldInfo? AlertsShown = AccessTools.Field(typeof(TimedAlert), "All");
    private static readonly FieldInfo? AlertText = AccessTools.Field(typeof(TimedAlert), "_displayName");
    private static readonly FieldInfo? AlertExpires = AccessTools.Field(typeof(TimedAlert), "_expirePlayerTime");

    /// <summary>
    /// The words of the warning KSA has just put up, which each of its alerts does a line before it
    /// stops the warp: the one shown longest from now, if it went up this moment. Read from KSA's
    /// list, since a prefix on <c>TimedAlert.CreateWarning</c> never runs: it is one line, and the JIT
    /// writes it into each caller. Nothing when KSA's list is not where it was.
    /// </summary>
    private static string NewestWarning()
    {
        if (AlertsShown?.GetValue(null) is not System.Collections.IList shown || AlertText is null || AlertExpires is null) return "";
        (string text, double expires) = ("", double.NegativeInfinity);
        foreach (object? a in shown)
        {
            if (a is not null && AlertExpires.GetValue(a) is double e && e > expires && AlertText.GetValue(a) is string s) (text, expires) = (s, e);
        }
        // Every alert that stops a warp is shown for ten seconds.
        return expires > Program.GetPlayerTime() + 9.0 ? text : "";
    }

    private static void BeforeNamedSpeed(ref SimSpeed speed)
    {
        if (Held() is not { } held || Math.Abs(held - speed.Value) <= 1e-9) return;
        if (PlayersOwnWord()) Wanted(speed.Value);
        speed = new SimSpeed(held);
    }

    // Set by the player's own input event and taken by the one speed write that follows it. KSA
    // applies the event and sets the speed in the same breath, so there is nothing in between for
    // this to be mistaken for.
    private static bool _playerAsked;

    // Only an event carrying a speed, because only that one reaches a setter: KSA builds this with a
    // speed for a pick from its own simulation-speed menu and for the console's speed command, and
    // with an action alone for the three warp keys, which Step takes whole and which never reach a
    // setter to spend this. Set for one of those and it would still be standing when something else
    // wrote the speed later in the same frame -- a craft wrecked, a menu shut, another mod -- and
    // that write would be read as the player's. Cleared at the end of the frame as well, for the
    // pick that is refused before it reaches a setter.
    private static void BeforePlayerSpeed(ref InputEvents.SimSpeedData __instance) =>
        _playerAsked = __instance.Speed.HasValue;

    private static bool PlayersOwnWord()
    {
        bool asked = _playerAsked;
        _playerAsked = false;
        return asked;
    }

    private static void Wanted(double speed)
    {
        try
        {
            Sync.WantSpeed(speed);
        }
        catch (Exception e)
        {
            Complain("asking the others for a warp", e);
        }
    }

    private static bool BeforeDestroy(Vehicle vehicle, VehicleDestructionEvent destructionEvent)
    {
        try
        {
            Sync.WreckedUnspared(vehicle, "destroyed");
            if (!Sync.Spared(vehicle)) return true;
            Sync.SparedFrom(vehicle, $"being wrecked ({destructionEvent.Cause}, {destructionEvent.PeakGLoad:0.0} g)");
            return false;
        }
        catch (Exception e)
        {
            Complain("sparing another player's craft", e);
            return true;
        }
    }

    // ---------------------------------------------------------------- the transfer planner, kept on its craft
    //
    // TEMPORARY: KSA transfer planner workaround -- a bug in KSA, not in this mod. Remove this whole
    // section (down to "end of TEMPORARY") when KSA is fixed: see the banner in Planner.cs.

    private static (Astronomical? Source, Astronomical? Destination) _plannerHeld;

    private static Astronomical? _leaving;

    private static void BeforeDeregister(Astronomical astronomical)
    {
        try
        {
            // Before, because this is also where KSA takes the craft out of its body's children.
            if (astronomical is Vehicle v) Planner.StopCalculating($"{v.Id} left this world");
            _plannerHeld = Planner.Held();
            _leaving = astronomical;
        }
        catch (Exception e)
        {
            Complain("keeping the transfer planner on its craft", e);
        }
    }

    // Not one Deregister a craft: KSA empties the lookup itself, so the planner is let go before.
    private static void BeforeDestroyAll()
    {
        try
        {
            Planner.LetGo("this world's craft are all being taken away");
        }
        catch (Exception e)
        {
            Complain("keeping the transfer planner on its craft", e);
        }
    }

    private static void BeforeRename(Vehicle vehicle)
    {
        try
        {
            _plannerHeld = Planner.Held();
            _leaving = null;
        }
        catch (Exception e)
        {
            Complain("keeping the transfer planner on its craft", e);
        }
    }

    // A finalizer, so a change that throws halfway still leaves the planner pointing somewhere real.
    private static void AfterLookupChanged()
    {
        try
        {
            Planner.Repoint(_plannerHeld, _leaving);
        }
        catch (Exception e)
        {
            Complain("keeping the transfer planner on its craft", e);
        }
        finally
        {
            _plannerHeld = default;
            _leaving = null;
        }
    }

    // ---------------------------------------------------------------- end of TEMPORARY: KSA transfer planner workaround

    /// <summary>
    /// A forecast of nothing, rather than the game ended, when KSA's cached list of a circuit's
    /// batteries points past the craft's battery states, and the list made again for the next look.
    ///
    /// <para>A bug in KSA 2026.11.25.5949: <c>ElectricalCircuits</c> keeps the batteries it found,
    /// and compacting the parts a craft has handed to another (<c>PartTree.CompactTransferredOut</c>)
    /// renumbers the states without marking it dirty. It is drawn every frame, so a craft in that
    /// state ended the game every time it came into view: one player on ksamp.gg four times in four
    /// minutes, each about eighty seconds after joining a world holding a docked station.</para>
    /// </summary>
    private static Exception? AfterPowerForecast(Exception? __exception, PartTree tree)
    {
        if (__exception is not (IndexOutOfRangeException or ArgumentOutOfRangeException)) return __exception;
        try
        {
            tree.MarkDerivedDirty(DerivedData.ResourceGroups);
            Complain($"KSA's power forecast for {tree.OwningVehicle?.Id ?? "a craft"}", __exception);
        }
        catch (Exception)
        {
        }
        return null;
    }

    /// <summary>
    /// False spares the craft's parts. KSA's other way of wrecking a craft, and the one a crash
    /// takes: parts past their crash tolerance on contact are failed here rather than through a
    /// destruction event, and <c>PhysicsBubble</c> stands that path down in favour of this one
    /// wherever there is terrain, ocean or vehicle contact -- so <see cref="BeforeDestroy"/> is
    /// never reached by a crash at all.
    ///
    /// <para>Another player's craft is in this game's own physics whenever it is near enough to have
    /// a bubble, and the corrections written to hold it on its owner's states are contact pressure
    /// this world has and its owner's world never did. Unguarded, this game blew the parts off a
    /// rocket that was whole in the world that owns it: under half the part count they are exploded
    /// and isolated one at a time and the hull flies on without them, at half or more the craft goes
    /// whole, and nothing is sent about either, because this game does not own the craft. What the
    /// two players saw of one rocket simply disagreed.</para>
    ///
    /// <para>Refusing <c>Apply</c> leaves nothing stuck: the caller nulls the event on its next line
    /// whatever this answers, so <c>PartFailure.Detect</c> is free to raise another next frame and
    /// have it refused again, which is what the prefix above does all the while a puppet is being
    /// held against the ground.</para>
    /// </summary>
    private static bool BeforePartFailure(PartFailureEvent __instance, Vehicle vehicle)
    {
        try
        {
            Sync.WreckedUnspared(vehicle, "failing parts");
            if (!Sync.Spared(vehicle)) return true;
            Sync.SparedFrom(vehicle, __instance.DestroyWholeVehicle ? "coming apart whole" : $"{__instance.FailedParts.Count} parts failing");
            return false;
        }
        catch (Exception e)
        {
            Complain("sparing another player's craft from a part failure", e);
            return true;
        }
    }

    /// <summary>
    /// False refuses the docking. KSA docks two craft by taking the lighter into the heavier in the
    /// world whose physics saw the two ports touch, and a craft is one player's: docked with another
    /// player's here, this player's rocket went into a copy of theirs and was gone from every world,
    /// while its owner flew on with the 89 parts they had and this world held 178 under the same
    /// name, put back where it was told every frame. So neither of two players' craft is taken into
    /// the other's, the same rule as for <see cref="BeforePartFailure"/>: what this world's physics
    /// does to another player's craft stays undone.
    /// </summary>
    private static bool BeforeDocking(Vehicle thisVehicle, Vehicle otherVehicle, ref Vehicle? __result, ref PoseChange consumedToCombined)
    {
        try
        {
            if (Sync.MayDock(thisVehicle, otherVehicle)) return true;
            (__result, consumedToCombined) = (null, PoseChange.Identity);
            return false;
        }
        catch (Exception e)
        {
            Complain("keeping two players' craft from docking", e);
            return true;
        }
    }

    /// <summary>
    /// After KSA has docked two craft, which takes the first into the second and leaves one: the
    /// one that went is nobody's to say gone unless somebody does. See <see cref="Sync.Docked"/>.
    /// </summary>
    private static void AfterDocking(Vehicle thisVehicle, Vehicle otherVehicle)
    {
        try
        {
            Sync.Docked(thisVehicle, otherVehicle);
        }
        catch (Exception e)
        {
            Complain("saying a docked craft is gone", e);
        }
    }

    /// <summary>
    /// False refuses the undocking: another player's craft comes apart when their game says it
    /// has, and its port's menu is on this player's screen as well.
    /// </summary>
    private static bool BeforeUndocking(Vehicle oldVehicle, ref Vehicle? __result, ref PoseChange combinedToSplit)
    {
        try
        {
            if (!Sync.IsPuppet(oldVehicle)) return true;
            (__result, combinedToSplit) = (null, PoseChange.Identity);
            return false;
        }
        catch (Exception e)
        {
            Complain("keeping another player's craft docked", e);
            return true;
        }
    }

    /// <summary>After KSA has split a docked craft in two. See <see cref="Sync.Undocked"/>.</summary>
    private static void AfterUndocking(Vehicle oldVehicle, Vehicle? __result)
    {
        try
        {
            Sync.Undocked(oldVehicle, __result);
        }
        catch (Exception e)
        {
            Complain("leaving an undocked craft for the player it was", e);
        }
    }

    /// <summary>
    /// False spares the craft. The other half of <see cref="BeforeDestroy"/>: wrecking a craft goes
    /// through the destruction event, but deleting one does not.
    ///
    /// <para>The universe manifest's Delete, its Recover and its Clear Debris all put the craft in
    /// <c>InputEvents.VehicleDestroyBuffer</c> -- so a player could take another player's craft out
    /// of their own world from a menu, with the owner still flying it. Nothing went to anybody else,
    /// so it came back within <c>RebuildEverySeconds</c> looking like a glitch.</para>
    ///
    /// <para>The buffer and not <c>Universe.DestroyVehicle</c>, which it ends in: that call is also
    /// how KSA frees breakup slots and expires debris, and how this mod takes a craft away. Refusing
    /// it wholesale would leave a game unable to clean up after a breakup, which is the ceiling
    /// already in the logs.</para>
    ///
    /// <para>A craft of this player's own is theirs to delete, and the sending round sees it has
    /// gone and tells everybody -- unless the operator has protected it, which is a craft kept from
    /// <c>clear</c> and so from the one button that does to it what <c>clear</c> would.</para>
    /// </summary>
    private static bool BeforeDelete(ref InputEvents.VehicleDestroyData __instance)
    {
        try
        {
            if (__instance.Vehicle is not { } v) return true;
            // Refused here either way; an admin's is asked of the server, which takes it out of
            // every game at once, the owner's too.
            if (Sync.IsPuppet(v))
            {
                Sync.RefuseDelete(v);
                return false;
            }
            // Abandon, the manifest's Delete, its Recover and its Clear Debris all come through
            // here, and a craft the operator protected is not any one player's to remove by them.
            if (!Sync.IsProtected(v)) return true;
            Log.Info($"refused to remove {v.Id}: it is protected on this server");
            TimedAlert.CreateWarning(Sync.Trusted
                ? $"{v.Id} is protected. Unlock it in the universe manifest to delete it."
                : $"{v.Id} is protected, so it can't be abandoned, recovered or deleted.");
            return false;
        }
        catch (Exception e)
        {
            Complain("sparing another player's craft", e);
            return true;
        }
    }

    // False leaves the craft and its crew as they are. Recover sends the crew home before it asks
    // for the craft to go, so refused only where the going is (BeforeDelete) it would empty a
    // protected craft and leave it standing.
    private static bool BeforeRecover(Vehicle __instance)
    {
        try
        {
            // Another player's: recovering it here would send its crew home from this world
            // alone, and the craft itself is refused where it goes.
            if (Sync.IsPuppet(__instance))
            {
                Sync.RefuseDelete(__instance);
                return false;
            }
            if (!Sync.IsProtected(__instance)) return true;
            Log.Info($"refused to recover {__instance.Id}: it is protected on this server");
            TimedAlert.CreateWarning($"{__instance.Id} is protected by an admin, so it can't be abandoned, recovered or deleted.");
            return false;
        }
        catch (Exception e)
        {
            Complain("sparing a protected craft from being recovered", e);
            return true;
        }
    }

    // False leaves control where it is. A craft another player flies is watched, never taken: without
    // this the player can still point at it and press keys, and what they do to it happens here alone.
    // The warp keys, by which way they point: the speed the game works these out from is this
    // world's, nudged off the round number to hold the server's clock, and a step from there is a
    // step from the wrong rung.
    private static bool BeforeFaster() => !Step(1);

    private static bool BeforeSlower() => !Step(-1);

    private static bool BeforeNormalSpeed() => !Step(0);

    private static bool Step(int direction)
    {
        try
        {
            // Not from a menu that has stopped this world. The speed itself is already left alone
            // while paused -- see Held -- but a warp key went straight past that and put the
            // question to everybody: a player sat in the escape menu could ask the whole room to run
            // at ten times speed, see nothing of it, and not be running at it themselves until they
            // came out. Taken and ignored, as the keys are at either end of the ladder.
            if (Paused()) return true;
            return Sync.StepSpeed(direction);
        }
        catch (Exception e)
        {
            Complain("taking a warp key", e);
            return false;
        }
    }

    // The camera is already on it by the time this runs: KSA follows first and takes control after,
    // so a refusal leaves the player watching rather than nowhere. Said once a minute a craft, since
    // every click on it comes back through here: said whenever it was another craft than the last,
    // stepping between two of somebody's craft said it twelve times in three seconds.
    private static readonly Dictionary<Vehicle, double> Refused = [];
    private const double RefusedSaidEverySeconds = 60.0;

    private static bool BeforeControl(Vehicle? value)
    {
        if (!Others(value))
        {
            Sync.ChoseToFly(value);
            return true;
        }
        double now = Sync.Wall();
        if (now - Refused.GetValueOrDefault(value!, double.NegativeInfinity) >= RefusedSaidEverySeconds)
        {
            foreach (Vehicle gone in Refused.Keys.Where(v => !World.IsAlive(v)).ToArray()) Refused.Remove(gone);
            Refused[value!] = now;
            string whose = Sync.OwnerOf(value!) is { Length: > 0 } name ? $"{name}'s" : "another player's";
            Sync.Say($"{value!.Id} is {whose}, so you're watching it rather than flying it: the gauges are its, and your keys do nothing until you go back to your own");
        }
        return false;
    }

    // While the camera is on another player's craft, see Sync.Observed. Not handled, so the keys
    // KSA's camera and menus take still reach them.
    private static bool BeforeVehicleKey(Vehicle __instance, ref bool __result)
    {
        KeysToCraft++;
        if (!Unseen(__instance)) return true;
        KeysKeptBack++;
        __result = false;
        return false;
    }

    /// <summary>Keys that reached a craft's own handler, and of them those kept from the controlled craft while another player's is watched: for the bridge.</summary>
    public static int KeysToCraft, KeysKeptBack;

    private static bool Unseen(Vehicle v) => Sync.Observed is not null && ReferenceEquals(v, Program.ControlledVehicle);

    // KSA fills the gauges from the craft it controls and nothing else; puppets' navball data is
    // brought up to date each frame like any craft's.
    private static void BeforeGauges(ref Vehicle vehicle)
    {
        if (Sync.Observed is { } seen && ReferenceEquals(vehicle, Program.ControlledVehicle)) vehicle = seen;
    }

    private static void BeforeNavBall(ref Vehicle vehicle)
    {
        if (Sync.Observed is { } seen && ReferenceEquals(vehicle, Program.ControlledVehicle)) vehicle = seen;
    }

    // The hatch's own EVA button never calls PerformEvaForSeat: it queues the spawn straight off, so
    // the refusal has to sit where the queue is emptied, which is here.
    private static bool BeforeSpawnEva(Vehicle vehicle)
    {
        try
        {
            // Taken first, if nobody holds it: an unclaimed craft is nobody's to refuse, so two
            // games looking at one capsule would each send the same kitten out of it.
            if (Sync.TakeBeforeEva(vehicle)) return true;
        }
        catch (Exception e)
        {
            Complain("taking a craft before its crew is sent out", e);
            return true;
        }
        Sync.Say($"{vehicle.Id} is {Sync.OwnerOf(vehicle)}'s, so only they can send its crew out");
        return false;
    }

    // __result is KSA's own answer and must be its type exactly, or Harmony refuses the patch at
    // install and the refusal below never happens. SeatTaken, of the answers it has, is the one
    // that is true: the craft is somebody's, and this game is not them.
    private static bool BeforeBoard(Vehicle host, ref CrewSeatResult __result)
    {
        if (!Others(host)) return true;
        __result = CrewSeatResult.SeatTaken;
        return false;
    }

    // ##################################################################################################
    // ##                                                                                              ##
    // ##   TEMPORARY: A WORKAROUND FOR A BUG IN KSA ITSELF. DELETE THIS SECTION WHEN KSA FIXES IT.     ##
    // ##                                                                                              ##
    // ##   Reported to RocketWerkz on 2026-11-30 against KSA 2026.11.25.5949: "Boarding a craft with   ##
    // ##   two Mk1 Command Pods seats the kitten in the wrong pod (or refuses with SeatTaken)". The    ##
    // ##   report's saves, BoardWrongPod and BoardSeatTaken, reproduce it every time in UNMODDED KSA:  ##
    // ##                                                                                              ##
    // ##       KSA.exe -load BoardWrongPod     B   -> Hepuff sits in the Gemini7 pod, not the Rocket's ##
    // ##       KSA.exe -load BoardSeatTaken    B   -> "'Hepuff' could not board 'Gemini7': SeatTaken"  ##
    // ##                                                                                              ##
    // ##   On every KSA upgrade, look at KittenEva.BoardVehicle in the decompiled game. If it no       ##
    // ##   longer passes AddCrew (seat.Parent.FullPart.Id, seat.TemplateId) but seats the hatch's own  ##
    // ##   IVASeat, or those saves now seat Hepuff in the Rocket's pod, remove ALL of:                 ##
    // ##                                                                                              ##
    // ##     - Hooks.cs: the three patches under "TEMPORARY: KSA boarding workaround" in Install,     ##
    // ##       this section (down to "end of TEMPORARY: KSA boarding workaround"), and the AddCrew   ##
    // ##       line in PinTheSignatures                                                              ##
    // ##     - docs/DESIGN.md: "A kitten seated behind the hatch it boarded by"                       ##
    // ##                                                                                              ##
    // ##   grep -rn "KSA boarding workaround" finds every one of them.                                ##
    // ##                                                                                              ##
    // ##################################################################################################

    // ---------------------------------------------------------------- TEMPORARY: KSA boarding workaround

    // The seat behind the hatch a kitten is climbing in by, for the length of KSA's BoardVehicle.
    private static IVASeat? _boardingSeat;

    private static void BeforeBoardRememberSeat(EVADoor door) => _boardingSeat = door?.AlignedSeat;

    private static Exception? AfterBoard(Exception? __exception)
    {
        _boardingSeat = null;
        return __exception;
    }

    /// <summary>
    /// A kitten seated behind the hatch it climbed in by, rather than in the first seat of the same
    /// name on any part of the same kind.
    ///
    /// <para>A bug in KSA 2026.11.25.5949: <c>BoardVehicle</c> passes <c>AddCrew</c> the hatch's seat
    /// as a part template id and a seat id, and <c>AddCrew</c> takes the first match in the whole
    /// craft. A station with two capsules of one kind docked to it seats a kitten boarding the second
    /// in the first, and an empty seat there is usually the one it has just got out of: on ksamp.gg
    /// on 2026-11-30 a kitten walked across Purrpose One to its other MediumCapsuleA, climbed in and
    /// was back in the capsule it had left.</para>
    /// </summary>
    private static bool BeforeAddCrew(Vehicle __instance, KeyHash kittenHash, ref CrewSeatResult __result)
    {
        try
        {
            if (_boardingSeat is not { } wanted) return true;
            bool aboard = false;
            foreach (IVASeat seat in __instance.Parts.Modules.Get<IVASeat>())
            {
                if (seat.AssignedKittenHash == kittenHash) return true;
                aboard |= ReferenceEquals(seat, wanted);
            }
            if (!aboard) return true;
            __result = wanted.AssignedKittenHash != KeyHash.Zero
                ? CrewSeatResult.SeatTaken
                : Vehicle.SetSeatCrew(wanted, kittenHash, __instance.Id, __instance.HasLaunched);
            return false;
        }
        catch (Exception e)
        {
            Complain("seating a kitten behind the hatch it climbed in by", e);
            return true;
        }
    }

    // ---------------------------------------------------------------- end of TEMPORARY: KSA boarding workaround

    // Shown on a craft this game may not empty? Then not shown. The refusal still stands behind it;
    // this is only so nobody presses a button that was never going to work.
    private static bool BeforeHatchMenu(Vehicle vehicle, ref bool __result)
    {
        if (!Others(vehicle)) return true;
        __result = false;
        return false;
    }

    private static bool BeforeEva(Vehicle vehicle, ref EvaRequest __result)
    {
        try
        {
            if (Sync.TakeBeforeEva(vehicle)) return true;
        }
        catch (Exception e)
        {
            Complain("taking a craft before its crew is sent out", e);
            return true;
        }
        // Anything but Queued is a refusal, and this one is nothing to do with the seat or the
        // roster: there is no way out of a craft that is not this game's to open.
        __result = EvaRequest.NoDoor;
        return false;
    }

    private static bool Others(Vehicle? craft)
    {
        try
        {
            return craft is not null && Sync.IsTheirs(craft);
        }
        catch (Exception e)
        {
            Complain("telling another player's craft from this game's", e);
            return false;
        }
    }

    /// <summary>Whether KSA has stopped this player's world for a menu of its own.</summary>
    internal static bool Paused() =>
        Program.IsEditorOpen || EscMenu.Open || GameSettings.Show || GameSaves.IsOpen || VehicleSaves.IsOpen;


    /// <summary>Called once at the end of every frame, from the mod's own frame hook.</summary>
    public static void EndOfFrame() => _playerAsked = false;

    private static double? Held()
    {
        try
        {
            // Held to the shared speed even while a menu is open, the vehicle editor included.
            // Escape, the settings and the save lists all stop the world (Program.UpdateMenuPause),
            // and the editor stops it every frame it is open (Program.PrepareFrame); a craft that
            // stops when its pilot opens a menu is a craft that stops for nobody else: the shared
            // clock runs on, so this player comes back behind it, and for as long as they are in
            // there every other game has their craft frozen at one universe time and then lets go of
            // it. One world has one time, and a menu is not a reason to leave it. The craft flown
            // into the editor is held still instead (Sync.HoldForTheEditor). What this does not do
            // is tell anybody about it -- see BeforeSpeed.
            return Sync.HeldSpeed;
        }
        catch (Exception e)
        {
            Complain("holding the simulation speed", e);
            return null;
        }
    }

    // The first of each in full, and then at every power of ten: a hook failing every frame would
    // write a line a frame. The first goes to the server too, so its log shows a game in trouble.
    private static void Complain(string what, Exception e)
    {
        int n = Complaints.AddOrUpdate(what, 1, (_, had) => had + 1);
        if (n == 1)
        {
            Log.Error($"{what} failed", e);
            Sync.NoteLater($"{what} failed: {e.GetBaseException().GetType().Name}: {e.GetBaseException().Message}");
        }
        else if (IsPowerOfTen(n)) Log.Warn($"{what} has failed {n} times");
    }

    private static bool IsPowerOfTen(int n)
    {
        while (n >= 10 && n % 10 == 0) n /= 10;
        return n == 1;
    }

    // Never called: puts the patched methods in this assembly's metadata, so a KSA change to one is a build error.
    private static void PinTheSignatures(Vehicle v, SimStep step, SimSpeed named, VehicleDestructionEvent e,
                                        PartFailureEvent failed, KittenEva kitten, EVADoor door, IVASeat seat,
                                        Camera camera, VolumetricExhaustRenderer exhaust, VolumetricTrailRenderer trails,
                                        UncompressedSave save)
    {
        save.Load();
        GameSaves.Toggle();
        v.Recover();
        v.PrepareWorker(step);
        v.AddVolumetricExhaustInstances(camera, exhaust, 0.0);
        v.UpdatePlumeTrailEmitters(trails);
        Universe.SetSimulationSpeed(1.0, true);
        Universe.SetSimulationSpeed(named);
        Universe.DestroyVehicleFromEvent(v, e);
        failed.Apply(v);
        // TEMPORARY: KSA transfer planner workaround -- remove these three with it (see Planner.cs).
        v.System.Deregister(v);
        v.System.Rename(v, v.Id);
        v.System.DestroyAllVehicles();
        Program.ControlledVehicle = v;
        kitten.BoardVehicle(v, door);
        // TEMPORARY: KSA boarding workaround -- remove with it (see the banner above BeforeAddCrew).
        v.AddCrew(KeyHash.Zero, "", "");
        EVADoor.PerformEvaForSeat(v, seat);
    }
}
