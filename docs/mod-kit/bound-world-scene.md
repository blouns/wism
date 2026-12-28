# Build a Unity scene from a named base world

Use a new output scene and a closed template in a clean editor session. This workflow expects the validated game map. Its coordinates already match Unity. A city occupies the anchor, its eastern neighbor and the two cells immediately south. Leave working towers in the terrain layer. Feature packs and site anchor overlays are unsupported in this workflow.

Call `WismUnity.Playground.WorldKitSceneBuilder.BuildBoundSceneFromCommandLine` with Unity's `-executeMethod` and the following arguments.

- `modRoot=<folder>` points at the folder containing modroot.json.
- `bindings=<file>` supplies the JSON described below.
- `scene=Assets/Scenes/<world>.unity` names the new scene. The folder must already exist.

Use schemaVersion 1, coordinates "game", rootId, profileId, world, contentFingerprint and an assets object. Match the exact selection returned by profile verification. Supply project-relative asset paths beginning with `Assets/` for these keys.

| Key | Asset |
| --- | --- |
| template | Scene with a WorldTilemap and exactly one ArmyManager, FlagManager and CityManager |
| terrain/&lt;id&gt; | Tile for each terrain and site visual with its identifier in the asset name. Include terrain/Ruins as a RuinsTile |
| city/&lt;clan&gt; | CityTile with the clan ID and Castle in the name and four quadrant sprites in NW, NE, SW, SE order |
| marker/City and marker/&lt;site visual&gt; | Marker prefabs |
| army/&lt;clan&gt;/&lt;unit&gt; | Sprite prefab for each army type |
| flag/&lt;clan&gt;/&lt;size&gt; | Sprite prefab with ArmyFlagSize for each size from 1 through 8 |
| tower | Runtime tower sprite prefab |

Include Neutral and use matching clan and artwork IDs. The template supplies the rest of the scene, including any input, camera and interface objects. The builder saves a copy and leaves build settings alone. Reopen it to check the board, marker IDs, flag sizes and owned cities. Runtime launch still requires selecting the same named root and profile.

The generated marker inspectors list identifiers from the scene. Rebuild when the catalog changes. For a new bundled layout, use the context action on an empty ArmyManager or FlagManager. Existing serialized rows take precedence.
