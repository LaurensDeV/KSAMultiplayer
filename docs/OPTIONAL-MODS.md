# Optional mods on `mods.ksamp.gg`

The `mpmods` world (`mods.ksamp.gg`, port 50102) requires only `KSAMultiplayer`. Players may also
run any of the mods below, at any version, through the server's `optional-mods` setting. Its entry in the
`KSAMP_WORLDS` repository variable holds the list; this page explains which mods are on it and why.
The list was taken from the [Borea content index](https://ksamodding.github.io/content-index-releases/v1/index.json)
on 2026-12-01.

A mod can be optional only if it changes nothing but its own player's game and writes nothing
into a world that another game cannot read. That rules out any mod that adds parts, part modules,
resources, bodies or crew characters: a craft or save that uses them does not load in a game
without the mod. It also rules out mods that change physics, which would make two games disagree
about where a craft is. Whether a mod fits is read from its listing, not tested in a game, so a
mod is left out wherever its listing leaves that in doubt.

## Optional

| Mod | What it changes |
| --- | --- |
| CineCam | camera, takes and replays |
| CompactHUD | two readout windows |
| Compendium | a window about the loaded system |
| DarkSky | dims the skybox |
| DeltaVMap | a delta-v map and transfer planner |
| KittenEngineerRedux | readouts in the editor and in flight |
| KittenExtensionsContinued | XML patching; a library that MPFX, ShaderExtensions and others need |
| KsaBabel, KsaChinese | UI translation |
| KSATelemetryOverlay | a broadcast-style overlay |
| MeasureTools | a ruler and protractor |
| ModernUI | replaces the flight HUD; its controls go through the game's own code |
| ModMenu | a Mods menu that other mods use |
| MPFX, ShaderExtensions | post-processing shaders |
| newaa | anti-aliasing options |
| OhMyStars | constellation lines |
| PawPrints | blueprint drawings of a craft |
| RealStars | star and planet brightness, by shader |
| wobbly-windows | wobbly windows |

## Left out

| Mod | Why |
| --- | --- |
| AccelerationAbsorbers, FastAndPurrious, KSAero, KSA_SeaDragon, KSArmory, KSAStarship, Purrline*, SterlingOrbital | add parts |
| AdvancedFlightComputer, NodeLock | depend on a parts mod (KSAero, PurrlineTessera) |
| ExtendedPropellants | adds a resource and an engine reaction |
| KSP-Redux, KSP-Redux-OPM, LonelyPlanets | change the star system |
| PrincipiaKSA, KSARS | change physics |
| unscience | changes physics, parts and sizes |
| purr2d2 | a laser and a force that act on other craft |
| KSP-Characters, CharacterManager | crew characters that end up in saves |
| KSAGEffects | can kill crew, who are part of the shared world |
| inf_fuel | refills the player's own tanks: technically safe, but a fairness call |
| KITN, kRPC | fly craft for the player; KITN also has remote vessel control, which could reach another player's craft |
| GEE | builds launch towers at the pads that only this player's game has |
| RealAtmospheres | loads patched system data as well as shaders, so it may change drag |
| KSAMainMenu | replaces the menu that the PLAY MULTIPLAYER window takes over |
| flight_panel, Oxidizer.StarMap, rhai_studio | Oxidizer runs Rhai scripts, which may not show up in the mod list a game reports |
| KSA-Simplified-Chinese-Localization | patches the game's own files and starts from a script, rather than being a StarMap mod |

A server matches mods by the name in each mod's `mod.toml`, ignoring case, and these lists use the
content index's ids. The two are assumed to match, and nobody has checked that they do. If a mod on
the optional list is still refused, the refusal shows the name the game reports for it, and that
name goes on the list.
