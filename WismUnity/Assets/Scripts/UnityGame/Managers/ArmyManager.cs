using Assets.Scripts.Armies;
using Assets.Scripts.Editors;
using Assets.Scripts.Tilemaps;
using Assets.Scripts.UnityGame.Mapping;
using System;
using System.Collections.Generic;
using UnityEngine;
using Wism.Client.Core;
using Wism.Client.MapObjects;
using Wism.Client.Modules.Infos;

namespace Assets.Scripts.Managers
{
    public class ArmyManager : MonoBehaviour
    {
        internal const int ArmySortingOrder = TowerOwnershipVisual.MapSortingOrder + 1;
#if UNITY_EDITOR
        [ContextMenu("Initialize empty Army layout from bundled data")]
        private void InitializeEmptyLayout()
        {
            if (Application.isPlaying || (armiesByClan != null && armiesByClan.rows?.Length > 0)) return;
            var layout = new ArmyPrefabArrayLayout();
            layout.Initialize();
            UnityEditor.Undo.RecordObject(this, "Initialize Army layout");
            armiesByClan = layout;
            UnityEditor.PrefabUtility.RecordPrefabInstancePropertyModifications(this);
        }
#endif

        [SerializeField]
        private ArmyPrefabArrayLayout armiesByClan;

        [SerializeField]
        private GameObject towerPrefab;

        private Dictionary<string, GameObject> armiesByClanMap;
        private FlagManager flagManager;
        private readonly Dictionary<int, ArmyGameObject> armyDictionary = new Dictionary<int, ArmyGameObject>();
        private UnityManager unityManager;
        private WorldTilemap worldTilemap;
        private InputManager inputManager;
        private Tile[,] lastTowerMap;

        public Dictionary<int, ArmyGameObject> ArmyDictionary => this.armyDictionary;

        public WorldTilemap WorldTilemap { get => this.worldTilemap; set => this.worldTilemap = value; }
        public UnityManager UnityManager { get => this.unityManager; set => this.unityManager = value; }

        private bool isInitialized;

        public void Start()
        {
            Initialize();
        }

        public void FixedUpdate()
        {
            // The previous campaign may still be live while the scene loads its snapshot.
            if (!IsInitialized() || this.unityManager.AwaitingInitialLoad)
            {
                return;
            }

            DrawArmyGameObjects();
        }

        public void Initialize()
        {
            if (this.armiesByClan == null)
            {
                throw new InvalidOperationException("Army prefabs have not been mapped in armiesByClan");
            }

            this.armiesByClanMap = new Dictionary<string, GameObject>();
            for (int i = 0; i < this.armiesByClan.count; i++)
            {
                for (int j = 0; j < this.armiesByClan.rows[i].count; j++)
                {
                    this.armiesByClanMap.Add(
                        this.armiesByClan.rows[i].name + "_" + this.armiesByClan.rows[i].rowNames[j],
                        this.armiesByClan.rows[i].row[j]);
                }
            }

            this.flagManager = this.gameObject.GetComponent<FlagManager>();
            this.flagManager.Initialize();
            this.unityManager = GetComponentInParent<UnityManager>();
            this.worldTilemap = UnityUtilities.GameObjectHardFind("WorldTilemap")
                .GetComponent<WorldTilemap>();
            this.inputManager = this.unityManager.GetComponent<InputManager>();

            this.isInitialized = true;
        }

        public void Reset()
        {
            foreach (var ago in this.armyDictionary.Values)
            {
                Destroy(ago.GameObject);
            }
            this.armyDictionary.Clear();
        }

        public GameObject FindGameObjectKind(Army army)
        {
            if (!IsInitialized())
            {
                Initialize();
            }

            return this.armiesByClanMap[$"{army.Clan.Info.ArtworkClanName}_{army.ShortName}"];
        }

        public GameObject FindGameObjectKind(Clan clan, ArmyInfo armyInfo)
        {
            if (!IsInitialized())
            {
                Initialize();
            }

            return this.armiesByClanMap[$"{clan.Info.ArtworkClanName}_{armyInfo.ShortName}"];
        }

        public static Sprite ResolveSprite(Clan clan, string unit, Sprite fallback)
        {
            return UnityGame.ModKit.UnityPresentationSprites.TryGet($"army/{clan.ShortName}/{unit}", out var art)
                ? art : fallback;
        }

        public GameObject Instantiate(Army army, Vector3 worldVector, Transform parent)
        {
            var armyPrefab = FindGameObjectKind(army);
            if (armyPrefab == null)
            {
                Debug.LogFormat($"GameObject not found: {army.Clan.ShortName}_{army.ShortName}");
            }

            var armyGO = Instantiate(armyPrefab, worldVector, Quaternion.identity, parent);
            var renderer = armyGO.GetComponent<SpriteRenderer>();
            renderer.sortingOrder = ArmySortingOrder;
            renderer.sprite = ResolveSprite(army.Clan, army.ShortName, renderer.sprite);

            // Create flag objects for army GameObjects
            this.flagManager.Instantiate(army.Clan, 1, armyGO.transform);

            return armyGO;
        }

        internal bool IsInitialized()
        {
            return this.isInitialized;
        }

        internal void RemoveEliminatedArmyVisuals(IEnumerable<int> armyIds)
        {
            foreach (var id in armyIds)
            {
                if (!this.armyDictionary.TryGetValue(id, out var visual)) continue;
                if (visual.GameObject != null)
                {
                    visual.GameObject.SetActive(false);
                    Destroy(visual.GameObject);
                }
                this.armyDictionary.Remove(id);
            }
        }

        public void CleanupArmies()
        {
            // Find and cleanup stale game objects
            var toDelete = new List<int>(this.ArmyDictionary.Keys);
            foreach (Player player in Game.Current.Players)
            {
                IList<Army> armies = player.GetArmies();
                foreach (Army army in armies)
                {
                    if (this.ArmyDictionary.ContainsKey(army.Id))
                    {
                        // Found the army so don't remove it
                        toDelete.Remove(army.Id);
                    }
                }
            }

            // Remove objects missing from the game
            toDelete.ForEach(id =>
            {
                Destroy(this.ArmyDictionary[id].GameObject);
                this.ArmyDictionary.Remove(id);
            });
        }

        public void DrawArmyGameObjects()
        {
            if (Game.Current.Players.Count == 0)
            {
                RefreshTowerOwnershipVisuals();
                return;
            }

            foreach (Player player in Game.Current.Players)
            {
                // Create all the objects if not already present
                foreach (Army army in player.GetArmies())
                {
                    // Surrender changes the model owner without changing the army ID.
                    // Replace the old clan prefab as well as its flag.
                    if (this.ArmyDictionary.TryGetValue(army.Id, out var existing) &&
                        existing.RenderedClanShortName != army.Clan.ShortName)
                    {
                        existing.GameObject.SetActive(false);
                        Destroy(existing.GameObject);
                        this.ArmyDictionary.Remove(army.Id);
                    }
                    // Find or create and set up the GameObject connected to WISM MapObject
                    if (!this.ArmyDictionary.ContainsKey(army.Id))
                    {
                        Vector3 worldVector = this.WorldTilemap.ConvertGameToUnityVector(army.X, army.Y);
                        InstantiateArmy(army, worldVector);
                    }
                    else
                    {
                        this.ArmyDictionary[army.Id].GameObject.SetActive(false);
                    }
                }

                if (Game.Current.GameState == GameState.MovingArmy ||
                    Game.Current.GameState == GameState.SelectedArmy)
                {
                    // Reset the current tile for information panel 
                    var inputHandler = this.inputManager.InputHandler;
                    inputHandler.SetCurrentTile(null);
                }
            }

            // Draw only the "top" army for each army stack on the map
            // All clans must be prepared before drawing each stack once.
            foreach (Tile tile in World.Current.Map)
            {
                int armyId;
                // Draw visiting armies over stationed armies
                if (tile.HasVisitingArmies() && this.ArmyDictionary.ContainsKey(TopVisibleArmy(tile.VisitingArmies).Id))
                {
                    armyId = TopVisibleArmy(tile.VisitingArmies).Id;
                    this.unityManager.SetArmyCameraTarget(this.ArmyDictionary[armyId].GameObject.transform,
                        this.ArmyDictionary[armyId].Army.Player);

                    // Update the current tile for info panel
                    //var coords = WorldTilemap.ConvertUnityToGameVector(this.selectedArmyBox.transform.position);
                    //this.currentTile = World.Current.Map[coords.x, coords.y];
                }
                else if (tile.HasArmies() && this.ArmyDictionary.ContainsKey(TopVisibleArmy(tile.Armies).Id))
                {
                    armyId = TopVisibleArmy(tile.Armies).Id;
                }
                else
                {
                    // Not a "top" army
                    continue;
                }

                ArmyGameObject ago = this.ArmyDictionary[armyId];
                Vector3 vector = this.WorldTilemap.ConvertGameToUnityVector(ago.Army.X, ago.Army.Y);
                ago.GameObject.transform.position = vector;
                ago.GameObject.SetActive(true);
                var flagGO = ago.GameObject.GetComponentInChildren<ArmyFlagSize>();
                flagGO.UpdateFlagSize();
            }

            RefreshTowerOwnershipVisuals();
        }

        /// <summary>
        /// Pick a map sprite without reordering the combat stack. The selected
        /// visitors are passed separately from the garrison. Keep ties stable.
        /// </summary>
        public static Army TopVisibleArmy(IList<Army> stack)
        {
            Army top = null;
            var best = -1;
            for (int i = 0; i < stack.Count; i++)
            {
                var unit = stack[i];
                if (unit == null) continue;
                if (unit.CanFloat) return unit;
                var rank = unit is Hero ? 3 : unit.IsSpecial() ? 2 : unit.CanFly ? 1 : 0;
                if (rank <= best) continue;
                best = rank;
                top = unit;
            }

            return top;
        }

        internal void InstantiateArmy(Army army, Vector3 worldVector)
        {
            var armyGO = Instantiate(army, worldVector, this.WorldTilemap.transform);
            armyGO.SetActive(false);

            // Add to the instantiated army to dictionary for tracking
            ArmyGameObject ago = new ArmyGameObject(army, armyGO);
            this.ArmyDictionary.Add(army.Id, ago);
        }
        public void RefreshTowerOwnershipVisuals(bool discover = false)
        {
            if (this.worldTilemap == null)
            {
                return;
            }

            Tile[,] map;
            try
            {
                map = World.Current.Map;
            }
            catch (InvalidOperationException)
            {
                return;
            }

            if (map == null)
            {
                return;
            }

            var towerVisuals = FindObjectsOfType<TowerOwnershipVisual>(true);
            if (discover || this.lastTowerMap != map)
            {
                // Constructed towers have no authored scene object. Recreate them from saved tiles.
                var occupied = new HashSet<Vector2Int>();
                foreach (var visual in towerVisuals)
                {
                    var position = this.worldTilemap.ConvertUnityToGameVector(visual.transform.position);
                    occupied.Add(new Vector2Int(position.x, position.y));
                }
                foreach (var tile in map)
                {
                    if ((!tile.IsTower() && !tile.IsTowerRazed) || occupied.Contains(new Vector2Int(tile.X, tile.Y))) continue;
                    var prefab = this.towerPrefab != null ? this.towerPrefab : Resources.Load<GameObject>("RuntimeTower");
                    if (prefab == null) throw new InvalidOperationException("Runtime tower prefab is missing.");
                    var instance = Instantiate(prefab, this.worldTilemap.ConvertGameToUnityVector(tile.X, tile.Y),
                        Quaternion.identity, this.worldTilemap.transform);
                    instance.GetComponent<TowerOwnershipVisual>().RuntimeCreated = true;
                }
                towerVisuals = FindObjectsOfType<TowerOwnershipVisual>(true);
                this.lastTowerMap = map;
            }
            foreach (var towerVisual in towerVisuals)
            {
                var coords = this.worldTilemap.ConvertUnityToGameVector(towerVisual.transform.position);
                if (coords.x < 0 ||
                    coords.y < 0 ||
                    coords.x > map.GetUpperBound(0) ||
                    coords.y > map.GetUpperBound(1))
                {
                    continue;
                }

                var towerTile = map[coords.x, coords.y];
                // Scene markers can coincide with ordinary searchable sites in a loaded pack.
                // Keep the component discoverable so a later construction or load can reuse it.
                if (!towerVisual.RuntimeCreated && UnityGame.ModKit.ClassicArtwork.Active)
                {
                    bool visible = towerTile.IsTower() || towerTile.IsTowerRazed;
                    towerVisual.GetComponent<SpriteRenderer>().enabled = visible;
                    if (!visible) continue;
                }
                if (towerVisual.RuntimeCreated && !towerTile.IsTower() && !towerTile.IsTowerRazed)
                {
                    towerVisual.gameObject.SetActive(false);
                    Destroy(towerVisual.gameObject);
                    continue;
                }
                if (!towerTile.IsTower())
                {
                    towerVisual.SetRazed();
                    continue;
                }

                towerVisual.SetOwner(towerTile.TowerOwnerClanShortName);
            }
        }

    }
}
