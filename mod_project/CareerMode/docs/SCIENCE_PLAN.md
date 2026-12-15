# SFS 1.7 Career Mode — Realistic Science, Economy & Challenges Plan

## 1. Core Science Principles
- **Recovery-Only Science**: Conducting an experiment records raw science data inside the active vessel's command part (`Capsule` or `Probe` `ControlModule`), **not** directly into global Science. Global Science is only credited when a controlled vessel carrying pending data is safely **recovered on Earth**.
- **Loss Without Control**: Crafts without an active Probe or Capsule (`ControlModule` / vessel control) cannot retain telemetry. If a command module is destroyed or a vessel loses control/probes/capsules, any pending science on that craft is immediately destroyed.
- **Survives Quicksaves, Quickloads & Reverts**:
  - Pending unrecovered experiments live inside `variablesModule.stringVariables["__career_pending_sci"]` (serialized natively by SFS inside `PartSave.TEXT_VARIABLES` on every save, quicksave, and revert).
  - Banked Science total (`__sci:<amount>`), career init flag (`__career:init`), paid challenge markers (`__ch:<challengeId>`), and experiment completion counts (`__exp:<Body>|<Situation>`, `__rep:<Body>|<Situation>:<Count>`) live in `CareerState.main.state.unlocked_Upgrades`, rolling back cleanly on revert or quickload.
- **Flight Pending Science Window**: In-flight HUD includes a toggleable **Pending Science Window** listing vessel control status, itemized unrecovered experiments (`Body`, `Situation`, `1st Survey` vs `Telemetry`, and `Sci` payout), and total onboard pending science.

---

## 2. Situations & Detection Order
Every active rocket with valid `ControlModule` control evaluates its current body and flight situation in priority order:

| Situation | Key | Condition |
| :--- | :--- | :--- |
| **Landed / Splashed** | `landed` | Terrain clearance `<= 5 m` and speed `< 3.5 m/s` |
| **Atmospheric Flight** | `atmo` | Body has atmosphere physics (`HasAtmospherePhysics`) and vessel is inside atmosphere |
| **Flyby / Escape** | `flyby` | Hyperbolic escape or encounter trajectory (`PathType.Escape` or `PathType.Encounter`) |
| **Suborbital Trajectory** | `suborbital` | Outside atmosphere, closed trajectory (`PathType.Eternal`), periapsis below surface/atmosphere top |
| **Low Orbit** | `low_orbit` | Stable orbit above atmosphere/surface with apoapsis `<= Radius + max(AtmosphereHeight * 2.5, Radius * 0.45)` |
| **High Orbit** | `high_orbit` | Stable orbit with apoapsis above the Low Orbit threshold |

---

## 3. Non-Repeatable vs. Repeatable Experiments
- **First-Time Milestone Survey (`100%` Yield)**: Each `(Body, Situation)` awards 100% of its configured `economy.bodies[body].sci[situation]` science upon first Earth recovery.
- **Repeatable Telemetry Survey (Diminishing Returns)**: Repeating a recovered `(Body, Situation)` yields `repeat_fraction` (`25%`) scaled down (`25% -> 12.5% -> 8.3%`), capped at `max_repeats` (`3`). `Earth|landed` is strictly one-time (`max_repeats = 0`) to prevent launchpad farming.

---

## 4. Base Science Payouts Across All SFS 1.7 Bodies (`economy.bodies`)

| System / Body | Landed | Atmo | Suborbital | Flyby | Low Orbit | High Orbit |
| :--- | :---: | :---: | :---: | :---: | :---: | :---: |
| **Sun** | — | — | — | 180 | 420 | 280 |
| **Mercury** | 460 | — | 155 | 140 | 260 | 215 |
| **Venus** | 480 | 210 | 160 | 130 | 240 | 195 |
| **Earth** | 15 | 25 | 40 | 30 | 75 | 95 |
| **Moon** | 200 | — | 85 | 60 | 120 | 100 |
| **Near_Earth_Asteroid** | 220 | — | 80 | 65 | 130 | 105 |
| **Mars** | 340 | 140 | 130 | 110 | 210 | 170 |
| **Phobos / Deimos** | 240 | — | 90 | 80 | 145 | 120 |
| **Ceres** | 400 | — | 145 | 125 | 230 | 190 |
| **Jupiter** | — | 360 | 260 | 210 | 380 | 300 |
| **Io / Europa** | 520 / 560 | — | 210 / 220 | 175 / 185 | 320 / 340 | 260 / 275 |
| **Ganymede / Callisto** | 500 / 480 | — | 200 / 195 | 170 / 165 | 310 / 295 | 250 / 240 |
| **Saturn** | — | 440 | 310 | 260 | 460 | 360 |
| **Titan** | 720 | 320 | 240 | 210 | 390 | 320 |
| **Saturn Moons (Enceladus–Pan)** | 580–650 | — | 215–245 | 190–210 | 335–375 | 275–305 |
| **Uranus** | — | 540 | 370 | 320 | 560 | 440 |
| **Uranus Moons (Miranda–Puck)** | 720–790 | — | 265–290 | 230–255 | 405–445 | 335–365 |
| **Neptune** | — | 620 | 420 | 370 | 640 | 510 |
| **Triton / Proteus / Naiad** | 920 / 840 / 820 | — | 335–295 | 290–260 | 520–455 | 425–375 |
| **Pluto / Charon** | 1,050 / 980 | — | 380 / 355 | 330 / 310 | 600 / 560 | 490 / 455 |
| **Nix / Hydra** | 900 | — | 330 | 285 | 510 | 415 |

---

## 5. Realistic Mode Tech Tree, Part Costs & Hub Challenges
- **Starting Funds**: `$200,000` (`starting_funds_k = 200`).
- **Realistic Progression Curve**: Full tech tree totals **41,700 Sci** across 67 tiles. **Ion Engines (`4,500 Sci`, `$125,000`)** sit at the top of the propulsion branch, require both **`Vacuum Engines IV`** and **`Electric` (Solar Panels)**, and require multi-mission exploration of Jupiter/Saturn moons before unlock.
- **Engine Pricing by Thrust, Isp & Usability**:
  - `Ion Engine` (`$125,000`, highest Realistic Isp) > `Titan S1B` (`$95,000`) > `Osprey RD2` (`$88,000`) > `Cerberus R18` (`$62,000`) > `Albatross B4` (`$56,000`) > `Harrier L8` (`$38,000`) > `Valiant BW` (`$32,000`) > `Hawk 1D` (`$24,000`) > `Frontier P2` (`$18,000`) > `Valiant BV` (`$17,500`).
  - Solid Boosters scale from `Python S2` (`$2,800`) up to `Behemoth NE180` (`$62,000`) and `Gargantua NE432` (`$110,000`).
- **Earth Recovery Refunds**: **85%** within 5 km of the Space Center, **60%** elsewhere on Earth, **0%** off-world.
- **Hub Challenges Integration**: Adds custom Career Challenges (`Lunar Flyby`, `Lunar Sample Return`, `Mars Reconnaissance`, `Mars Orbit & Return`, `Venus Orbiter`, `Mercury Messenger`, `Dawn at Ceres`, `Ceres Sample Return`, `Juno at Jupiter`, `Europa Ocean Surveyor`, `Cassini at Saturn`, `Titan Atmospheric Orbiter`, `Titan Expedition Return`, `Ice Giant Explorer: Uranus/Neptune`, `New Horizons at Pluto`, `Pluto Sample Return`) directly into the Hub Challenges menu with Funds rewards shown and credited upon completion.
