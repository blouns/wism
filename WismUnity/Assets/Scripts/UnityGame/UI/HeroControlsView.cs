using System;
using System.Collections.Generic;
using System.Linq;
using Assets.Scripts.Managers;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using Wism.Client.Core;
using Wism.Client.MapObjects;

namespace Assets.Scripts.UI
{
    public sealed class HeroControlsView : MonoBehaviour
    {
        private UnityManager manager;
        private Font font;
        private Text heading;
        private Text details;
        private Text near;
        private Text companions;
        private RawImage heroMap;
        private MinimapArmyOverlay heroMarker;
        private Text empty;
        private RectTransform heroContent;
        private RectTransform itemContent;
        private ScrollRect heroScroll;
        private ScrollRect itemScroll;
        private Button go;
        private Button closeButton;
        private Action close;
        private Game game;
        private Player player;
        private bool finding;
        private readonly List<Hero> heroes = new List<Hero>();
        private readonly List<Button> heroButtons = new List<Button>();
        public IReadOnlyList<Hero> Heroes => heroes.AsReadOnly();
        public Hero SelectedHero { get; private set; }

        public void Initialize(UnityManager owner, Font face, Action dismiss)
        {
            manager = owner;
            font = face;
            close = dismiss;
            gameObject.AddComponent<Image>().color = new Color32(128, 128, 128, 255);
            var rect = (RectTransform)transform;
            rect.anchorMin = new Vector2(.06f, .10f);
            rect.anchorMax = new Vector2(.94f, .90f);
            rect.offsetMin = rect.offsetMax = Vector2.zero;
            heading = Label(transform, "HeroHeading", "Heroes", 26);
            Bounds(heading.rectTransform, new Vector2(0, 1), Vector2.one, new Vector2(20, -58), new Vector2(-148, -12));
            closeButton = MakeButton(transform, "CloseHeroes", "Close", close);
            Bounds((RectTransform)closeButton.transform, Vector2.one, Vector2.one,
                new Vector2(-128, -58), new Vector2(-16, -14));
            details = Label(transform, "HeroDetails", "", 18);
            Bounds(details.rectTransform, new Vector2(0, 1), Vector2.one, new Vector2(20, -102), new Vector2(-20, -62));
            near = Label(transform, "HeroNear", "", 18);
            Bounds(near.rectTransform, new Vector2(0, 1), Vector2.one, new Vector2(20, -134), new Vector2(-20, -106));
            companions = Label(transform, "HeroCompanions", "", 18);
            Bounds(companions.rectTransform, new Vector2(0, 1), Vector2.one, new Vector2(20, -166), new Vector2(-20, -138));
            heroScroll = List(transform, "HeroRoster", new Vector2(0, 0), new Vector2(.40f, 1),
                new Vector2(20, 84), new Vector2(-12, -174), out heroContent);
            itemScroll = List(transform, "HeroInventory", new Vector2(.40f, 0), new Vector2(.68f, 1),
                new Vector2(8, 84), new Vector2(-8, -174), out itemContent);
            BuildHeroMap();
            empty = Label(heroScroll.viewport, "NoHeroes", "No living heroes", 20);
            Bounds(empty.rectTransform, Vector2.zero, Vector2.one, new Vector2(12, 12), new Vector2(-12, -12));
            empty.alignment = TextAnchor.MiddleCenter;
            go = MakeButton(transform, "GoToHero", "Go to Hero", Navigate);
            Bounds((RectTransform)go.transform, Vector2.zero, Vector2.zero, new Vector2(20, 20), new Vector2(224, 64));
            WismUiSurface.Ensure(gameObject, "hero-controls", WismUiControlState.Normal,
                WismUiControlState.Selected, WismUiControlState.Disabled);
            gameObject.SetActive(false);
        }

        public void Open(bool find)
        {
            game = Game.Current;
            player = game.GetCurrentPlayer();
            finding = find;
            SelectedHero = null;
            heroes.Clear();
            Clear(heroContent);
            heroButtons.Clear();
            var choices = find ? player.GetArmies() : game.GetSelectedArmies();
            heroes.AddRange((choices ?? new List<Army>()).OfType<Hero>()
                .Where(IsCurrentHero).OrderBy(hero => hero.DisplayName, StringComparer.Ordinal).ThenBy(hero => hero.Id));
            heading.text = find ? "Heroes" : "Inventory";
            go.gameObject.SetActive(find);
            empty.text = find ? "No living heroes" : "No selected heroes";
            empty.gameObject.SetActive(heroes.Count == 0);
            for (int i = 0; i < heroes.Count; i++)
            {
                var hero = heroes[i];
                var button = MakeButton(heroContent, "HeroRow" + i,
                    $"{hero.DisplayName}\n({hero.Tile.X}, {hero.Tile.Y})", () => Show(hero));
                Row((RectTransform)button.transform, i, 64);
                var trigger = button.gameObject.AddComponent<EventTrigger>();
                var entry = new EventTrigger.Entry { eventID = EventTriggerType.Select };
                entry.callback.AddListener(_ => { Show(hero); Reveal(heroScroll, heroContent, heroes.IndexOf(hero), 64); });
                trigger.triggers.Add(entry);
                heroButtons.Add(button);
            }
            heroContent.sizeDelta = new Vector2(0, heroes.Count * 64);
            heroScroll.verticalNormalizedPosition = 1;
            gameObject.SetActive(true);
            Show(heroes.FirstOrDefault());
            EventSystem.current?.SetSelectedGameObject(closeButton.gameObject);
        }

        private bool IsCurrentHero(Hero hero) => hero != null && !hero.IsDead && hero.Player == player &&
            hero.Tile != null && player.GetArmies().Contains(hero) &&
            hero.Tile.X >= 0 && hero.Tile.Y >= 0 && hero.Tile.X < World.Current.Map.GetLength(0) &&
            hero.Tile.Y < World.Current.Map.GetLength(1) && World.Current.Map[hero.Tile.X, hero.Tile.Y] == hero.Tile;

        private void Show(Hero hero)
        {
            SelectedHero = hero;
            for (int i = 0; i < heroButtons.Count; i++)
                heroButtons[i].image.color = heroes[i] == hero ? new Color32(210, 198, 126, 255) : new Color32(158, 158, 158, 255);
            Clear(itemContent);
            details.text = hero == null ? player.Clan.DisplayName : $"{hero.DisplayName}  ({hero.Tile.X}, {hero.Tile.Y})";
            near.text = hero == null ? string.Empty : NearText(hero);
            companions.text = hero == null ? string.Empty : CompanionsText(hero);
            ShowHeroOnMap(hero);
            var items = hero?.Items;
            int count = items?.Count ?? 0;
            for (int i = 0; i < Math.Max(1, count); i++)
            {
                var item = count == 0 ? null : items[i];
                string text = item == null ? "No artifacts" :
                    $"{item.DisplayName}\nCombat {item.CombatBonus:+0;-0;0}   Command {item.CommandBonus:+0;-0;0}";
                var label = Label(itemContent, "InventoryItem" + i, text, 20);
                if (text.Contains("+")) label.gameObject.AddComponent<ReadablePlus>();
                Row(label.rectTransform, i, 76);
            }
            itemContent.sizeDelta = new Vector2(0, Math.Max(1, count) * 76);
            itemScroll.verticalNormalizedPosition = 1;
            go.interactable = finding && hero != null && IsCurrentHero(hero);
        }

        // A small copy of the main minimap that marks only the selected hero. It shares the
        // main minimap's texture and camera read-only, like the strategic reports do, so the
        // HUD minimap and its overlays are never rebound or recoloured by this panel.
        private void BuildHeroMap()
        {
            var area = new GameObject("HeroMapArea", typeof(RectTransform), typeof(Image)).GetComponent<RectTransform>();
            area.SetParent(transform, false);
            Bounds(area, new Vector2(.68f, 0), Vector2.one, new Vector2(0, 84), new Vector2(-20, -174));
            var backing = area.GetComponent<Image>();
            backing.color = new Color32(117, 117, 117, 255);
            backing.raycastTarget = false;
            var mapRect = new GameObject("HeroMap", typeof(RectTransform)).GetComponent<RectTransform>();
            mapRect.SetParent(area, false);
            Bounds(mapRect, Vector2.zero, Vector2.one, new Vector2(4, 4), new Vector2(-4, -4));
            heroMap = mapRect.gameObject.AddComponent<RawImage>();
            heroMap.raycastTarget = false;
            mapRect.gameObject.AddComponent<AspectRatioFitter>().aspectMode = AspectRatioFitter.AspectMode.FitInParent;
            var markerRect = new GameObject("HeroLocationMarker", typeof(RectTransform)).GetComponent<RectTransform>();
            markerRect.SetParent(mapRect, false);
            Bounds(markerRect, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            heroMarker = markerRect.gameObject.AddComponent<MinimapArmyOverlay>();
            heroMarker.raycastTarget = false;
        }

        private void ShowHeroOnMap(Hero hero)
        {
            if (heroMap == null || heroMarker == null) return;
            var minimap = UnityUtilities.GameObjectHardFind("Minimap");
            var source = minimap == null ? null : minimap.GetComponent<RawImage>();
            heroMap.texture = source == null ? null : source.texture;
            var fitter = heroMap.GetComponent<AspectRatioFitter>();
            var map = World.Current.Map;
            if (fitter != null && map.GetLength(1) > 0) fitter.aspectRatio = (float)map.GetLength(0) / map.GetLength(1);
            var cameraObject = GameObject.FindGameObjectWithTag("MinimapCamera");
            var camera = cameraObject == null ? null : cameraObject.GetComponent<Camera>();
            if (camera == null || manager == null || hero == null)
            {
                heroMarker.Bind(manager, camera, _ => false);
                return;
            }
            heroMarker.Bind(manager, camera, army => army == hero);
        }

        /// <summary>
        /// "In" the city or "At" the location the hero stands on, otherwise "Near" the closest
        /// city or location by tile distance (ties by name). Read-only over the world lists.
        /// </summary>
        private static string NearText(Hero hero)
        {
            var tile = hero.Tile;
            if (tile.City != null) return "In " + tile.City.DisplayName;
            if (tile.Location != null) return "At " + tile.Location.DisplayName;
            string best = null;
            long bestDistance = long.MaxValue;
            void Consider(string name, Tile place)
            {
                if (place == null || string.IsNullOrEmpty(name)) return;
                long dx = place.X - tile.X, dy = place.Y - tile.Y;
                long distance = dx * dx + dy * dy;
                if (distance < bestDistance || (distance == bestDistance && string.CompareOrdinal(name, best) < 0))
                {
                    best = name;
                    bestDistance = distance;
                }
            }
            foreach (var city in World.Current.GetCities())
            {
                if (city?.Tile == null) continue;
                foreach (var cityTile in CityTiles(city)) Consider(city.DisplayName, cityTile);
            }
            foreach (var location in World.Current.GetLocations())
                if (location != null) Consider(location.DisplayName, location.Tile);
            return best == null ? "Near: unknown" : "Near " + best;
        }

        private static IEnumerable<Tile> CityTiles(City city)
        {
            Tile[] tiles;
            try { tiles = city.GetTiles(); }
            catch (Exception) { tiles = new[] { city.Tile }; }
            return tiles.Where(tile => tile != null);
        }

        /// <summary>The other armies in the hero's own stack, grouped by type.</summary>
        private static string CompanionsText(Hero hero)
        {
            var tile = hero.Tile;
            var stack = tile.Armies != null && tile.Armies.Contains(hero) ? tile.Armies
                : tile.VisitingArmies != null && tile.VisitingArmies.Contains(hero) ? tile.VisitingArmies
                : tile.Armies;
            var others = (stack ?? new List<Army>())
                .Where(army => army != null && army != hero && !army.IsDead && army.Player == hero.Player)
                .GroupBy(army => army.DisplayName ?? string.Empty)
                .OrderBy(group => group.Key, StringComparer.Ordinal)
                .Select(group => group.Count() == 1 ? group.Key : $"{group.Key} x{group.Count()}")
                .ToList();
            return others.Count == 0 ? "Companions: none" : "Companions: " + string.Join(", ", others);
        }

        private void Navigate()
        {
            if (!finding || SelectedHero == null || game != Game.Current || player != game.GetCurrentPlayer() ||
                !IsCurrentHero(SelectedHero)) return;
            var hero = SelectedHero;
            close();
            manager.NavigateToHero(hero);
        }

        private void Update()
        {
            if (!Game.IsInitialized() || game != Game.Current || player != Game.Current.GetCurrentPlayer())
            { close(); return; }
            if (heroes.Any(hero => !IsCurrentHero(hero))) { close(); return; }
        }

        private Text Label(Transform parent, string name, string text, int size)
        {
            var label = WismUiFactory.CreateText(parent, name, text, size, TextAnchor.MiddleLeft);
            label.font = font;
            label.color = Color.black;
            label.resizeTextForBestFit = true;
            label.resizeTextMinSize = 12;
            label.resizeTextMaxSize = size;
            label.raycastTarget = false;
            return label;
        }

        private Button MakeButton(Transform parent, string name, string text, Action action)
        {
            var button = WismUiFactory.CreateButton(parent, name, text, "heroes." + name, "heroes." + name, overlapPriority: 100);
            button.image.color = new Color32(158, 158, 158, 255);
            var label = button.GetComponentInChildren<Text>();
            label.font = font;
            label.color = Color.black;
            label.fontSize = 20;
            label.resizeTextForBestFit = true;
            label.resizeTextMinSize = 12;
            label.resizeTextMaxSize = 20;
            button.onClick.AddListener(() => action());
            return button;
        }

        private ScrollRect List(Transform parent, string name, Vector2 min, Vector2 max,
            Vector2 insetMin, Vector2 insetMax, out RectTransform content)
        {
            var viewport = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(RectMask2D), typeof(ScrollRect));
            viewport.transform.SetParent(parent, false);
            var rect = (RectTransform)viewport.transform;
            Bounds(rect, min, max, insetMin, insetMax);
            viewport.GetComponent<Image>().color = new Color32(117, 117, 117, 255);
            content = new GameObject(name + "Content", typeof(RectTransform)).GetComponent<RectTransform>();
            content.SetParent(rect, false);
            content.anchorMin = Vector2.up;
            content.anchorMax = Vector2.one;
            content.pivot = Vector2.up;
            content.offsetMin = content.offsetMax = Vector2.zero;
            var scroll = viewport.GetComponent<ScrollRect>();
            scroll.viewport = rect;
            scroll.content = content;
            scroll.horizontal = false;
            scroll.movementType = ScrollRect.MovementType.Clamped;
            scroll.scrollSensitivity = 48;
            var track = new GameObject(name + "Scrollbar", typeof(RectTransform), typeof(Image), typeof(Scrollbar));
            track.transform.SetParent(rect, false);
            Bounds((RectTransform)track.transform, Vector2.right, Vector2.one, new Vector2(-18, 4), new Vector2(-4, -4));
            track.GetComponent<Image>().color = new Color32(65, 65, 65, 255);
            var handle = new GameObject("Handle", typeof(RectTransform), typeof(Image));
            handle.transform.SetParent(track.transform, false);
            handle.GetComponent<Image>().color = new Color32(200, 200, 200, 255);
            var bar = track.GetComponent<Scrollbar>();
            bar.handleRect = (RectTransform)handle.transform;
            bar.targetGraphic = handle.GetComponent<Image>();
            bar.direction = Scrollbar.Direction.BottomToTop;
            scroll.verticalScrollbar = bar;
            scroll.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.AutoHide;
            content.offsetMax = new Vector2(-24, 0);
            return scroll;
        }

        private static void Reveal(ScrollRect scroll, RectTransform content, int index, float height)
        {
            float top = content.anchoredPosition.y;
            if (index * height < top) top = index * height;
            else if ((index + 1) * height > top + scroll.viewport.rect.height)
                top = (index + 1) * height - scroll.viewport.rect.height;
            content.anchoredPosition = new Vector2(0, Mathf.Clamp(top, 0, Mathf.Max(0, content.rect.height - scroll.viewport.rect.height)));
        }

        private static void Row(RectTransform rect, int index, float height)
        {
            rect.anchorMin = Vector2.up;
            rect.anchorMax = Vector2.one;
            rect.pivot = Vector2.up;
            rect.sizeDelta = new Vector2(0, height - 4);
            rect.anchoredPosition = new Vector2(0, -index * height);
        }

        private static void Clear(Transform parent)
        {
            foreach (Transform child in parent) { child.gameObject.SetActive(false); Destroy(child.gameObject); }
        }

        private static void Bounds(RectTransform rect, Vector2 min, Vector2 max, Vector2 offsetMin, Vector2 offsetMax)
        {
            rect.anchorMin = min; rect.anchorMax = max;
            rect.offsetMin = offsetMin; rect.offsetMax = offsetMax;
        }
    }
}
