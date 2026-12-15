# Realistic Career Mode (SFS mod)

Base project for the 1.7 Career Mode work. Targets .NET Framework 4.8, patches the game with Harmony.

## Open and build in JetBrains Rider
1. Open `CareerMode.sln`. Rider restores `Microsoft.NETFramework.ReferenceAssemblies`, so net48 builds on any OS.
2. `Dependencies/` already holds the nine game DLLs from your extract (they are git-ignored).
   After a game update, re-copy them from `Spaceflight Simulator_Data/Managed`.
3. Copy `CareerMode/env.props.example` to `CareerMode/env.props` and set `ModsFolder`.
4. Build. The DLL and `Data/` are copied to `<ModsFolder>/CareerMode/` on every build.
   The folder name and the DLL name must match (`CareerMode` / `CareerMode.dll`), the loader requires it.
5. Start the game, enable the mod, and check the log for lines starting with `[CareerMode]`.

## Reference DLLs must match your installed game
`Dependencies/` now holds the **1.7** DLLs you supplied (`Assembly-CSharp.dll` is 1,299,456 bytes). Refresh them from `Spaceflight Simulator_Data/Managed/` after any game update, and run the mod on a matching game build.
`<game>/Spaceflight Simulator_Data/Managed/` (at least `Assembly-CSharp.dll`). Compiling against a different build
causes runtime `MissingFieldException`/`MissingMethodException` errors.

## Required dependencies: UITools & CompositeParts
1. `UITools`: copy the real `UITools.dll` from your game's `Mods/UITools` folder into `Dependencies/` before building.
2. `CompositeParts`: build or download `CompositeParts.dll` from `https://github.com/Tserieskinda/Composite-Parts-Dependency-Mod`, copy `CompositeParts.dll` into `Dependencies/`, and make sure `CompositeParts` is installed and enabled in your game's `Mods/` folder.
   - `CareerMode.csproj` references both DLLs with `<Private>False</Private>` and deploys `Blueprints/*.bp` into `<ModsFolder>/CareerMode/Blueprints/`.

## Composite BP-Edited Science Instruments
Six KSP-style composite science parts built from connected in-game SFS 1.7 blueprints (`Blueprints/*.bp`) are registered via `CompositePartsAPI.RegisterFromBlueprintJson` (with overlap clipping enabled cleanly even when the Part Clipping cheat is off), starting free with the **Thermometer** and progressing through the named Science branch (**Atmospheric Telemetry** → **Orbital Magnetometry** → **Planetary Core Drilling** → **Microgravity Laboratories** → **Deep-Space Spectrometry**):
- `cp_sci_thermometer` (**Thermometer**, `0.08t`, Starting Free / `$0`) — `1.10x` base (`1.40x` Lower/Upper Atmo & Landed)
- `cp_sci_barometer_pod` (**Barometric & Weather Sensor**, `0.15t`) — `1.25x` base (`1.80x` Lower/Upper Atmo & Landed)
- `cp_sci_magnetometer` (**Orbital Magnetometer Boom**, `0.35t`) — `1.50x` base (`2.10x` Low/High Orbit & Flyby)
- `cp_sci_surface_drill` (**Planetary Core Sampler**, `0.85t`) — `1.35x` base (`2.50x` Landed)
- `cp_sci_materials_bay` (**Microgravity Materials Lab**, `1.20t`) — `1.90x` base (`2.75x` Low/High Orbit & Suborbital)
- `cp_sci_deep_scanner` (**Deep-Space Spectrometer Array**, `1.65t`) — `2.40x` base (`3.25x` High Orbit, Flyby & Atmo)

Click or stage any mounted Science Instrument in flight (or press **Run Science Parts** in the Career HUD) to store boosted experiments in your active Capsule/Probe and bank them upon safe Earth recovery.

## What the mod adds to the game
- Create World menu: a **Career** mode button (cloned from the Challenge button).
- Build menu: a dedicated **Science** category tab containing all unlocked composite science instruments.
- Space centre (hub): **Research & Development**, **VAB Part-Count Upgrades**, and **Missions / Experiments** windows.
- World scene: Career HUD with Funds, Science, Conduct Science, Run Science Parts, Pending Science, Pod-to-Pod Data Transfer, and active Missions/Experiments.
- Launch economy & recovery refunds calibrated for realistic SFS 1.7 progression.

## Layout
- `CareerMod.cs`: mod entry (`Early_Load` loads data and applies Harmony patches; `Load` registers composite science parts).
- `Core/CompositeScienceParts.cs`: blueprint registration, multipliers, and click/stage activation handlers.
- `Blueprints/*.bp`: six SFS blueprint definitions compiled at startup by `CompositeParts`.
- `Core/CareerModels.cs`, `Core/CareerData.cs`: loads `Data/career_tech_tree.json` and validates links.
- `Core/TreeInjector.cs`, `Patches/TechTreePatches.cs`, `Patches/BuildCategoryPatches.cs`: replace the vanilla tech tree, enforce per-variant unlocks, and expose the Science Build tab.
- `Core/PartResolver.cs`: maps builder part ids to game parts (exact part name, or `Data/part_aliases.json`).
- `Core/ScienceSystem.cs`: recovery-only science calculations, instrument multipliers, and pod storage.

## First in-game run
1. Launch with a career world. The log prints `Registered 6/6 composite science instruments` and `Tree built: N tiles, X/Y parts resolved`.
2. `Data/part_catalog.txt` is written once (every game part variant). Use `Data/part_aliases.json` to map or ignore custom part ids.
3. Open the Research tab to inspect or unlock **Atmospheric Telemetry** through **Deep-Space Spectrometry**, and find **Thermometer** ready immediately under the **Science** tab in Build.
