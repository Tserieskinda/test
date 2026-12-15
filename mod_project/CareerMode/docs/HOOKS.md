# Hook map (from the decompiled Assembly-CSharp, game 1.6.00.16)

Status: **read** = source read and API confirmed; **todo** = not yet investigated.

## Mode and state
- `WorldMode.Mode { Sandbox, Career, Challenge }`; `Base.worldBase.IsCareer` is the career check. (read)
- `CareerState.main.state` (`WorldSave.CareerState`): `funds`, `unlocked_Parts`, `unlocked_Upgrades`. (read)
- `CareerState.SetState(state)` runs when a save loads: already patched for diagnostics. (read)
- `HasFeature(throttleFeature / heatShieldFeature)` pointed at vanilla tiles; both are forced to true for now. (read)

## Money
- `CareerState.RewardFunds(double)` adds funds, `TryBuy(cost, onBuy)` spends them. (read)
- Vanilla unit is plain funds; the economy file uses k$ (`cost_k`), so multiply by 1000 at the boundary.
- Per-launch part cost and recovery refunds: need a hook at launch and at recovery. (todo: `SFS/World/EndMissionMenu.cs`, `SFS/World/GameMenus.cs`, `LogsModule`)

## Tech tree
- `TT_Builder.elements` holds `name_ID`, `parent_Name_ID`, `anchor`; tiles are `TT_PartPackData` (has `parts`, `cost`) and `TT_UpgradeData` (has `cost`). (read)
- `CareerState.HasPart` checks `ResourcesLoader.main.partPacks[...]`, `unlocked_Parts`, `unlocked_Upgrades`. (read)
- **Done (step 2, untested in game):** `TreeInjector` + `Patches/TechTreePatches.cs` replace the tree with the JSON one:
  runtime `TT_PartPackData` per tile (registered in `ResourcesLoader.main.partPacks`), `TT_Builder.elements` swapped in
  `SetupRuntimeDictionary`, `GetAssets` returns only our packs, hub roots re-pointed to `Basics`, `also_requires` enforced by
  patching `TechTreeData_Static.IsUnlocked`.
- The root tile is renamed to `Basics` internally because vanilla treats that pack as always owned (`TT_PartPackData.IsComplete`).
- Vanilla draws one parent line per tile; extra parents are enforced but not drawn.
- Tile price is still vanilla funds, set to the tile's science cost as a stand-in. The real science currency and gates are next
  (replace `TT_Parts.Buy` / `CareerState.TryBuy`).
- Builder anchors are absolute; vanilla anchors are parent-relative, so only the x offset is carried over (`TreeInjector.AnchorScaleX`),
  y uses the default row gap. Expect to tune spacing in game.
- Vanilla "tree complete" features are keyed to tile names `Landing` and part `Engine Valiant_0_0` (`WorldSave.CareerState.completedTree_*`); these must exist in the new tree or be re-pointed. (read)

## Challenges (money rewards)
- `Challenge.CollectChallenges()` builds the challenge list with ids like `Liftoff_0`, `Reach_Orbit`; ids match `challenge_rewards_k`. (read)
- Reward payout and repeatability: todo (`ChallengeRecorder`, `LogsModule`, `EndMissionMenu`).

## Science ("conduct science")
- No vanilla equivalent. Needs a new button in the world scene, a probe/capsule check, a (body, situation) dedupe list saved with the career, and crediting only after recovery on Earth. (todo)

## VAB part limit
- No part-count limit found in a first grep (`maxParts`, `PartLimit`). Likely patch `BuildManager` / `PartGrid` add path. (todo)

## UI and access (step 3, untested in game)
- `CreateWorldMenu.ModeIndices` (private static list) + `modeGroup.buttons` drive the mode buttons; a Career button is cloned and appended.
- Vanilla `CreateWorld` has a dead "test career" branch; it does nothing in this build.
- `HubManager.researchTab` / `OpenResearch()` open the tree; `EnterBuild` / `CloseResearch` block until `unlocked_Upgrades.Count > 0`, so both are replaced in career.
- UI is built with ModGUI (`SFS.UI.ModGUI.Builder`) plus UITools' `ClosableWindow` and `PositionSaver`.
