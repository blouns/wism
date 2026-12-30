using System;
using System.Globalization;
using System.Linq;
using Assets.Scripts.Managers;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using Wism.Client.Core;

namespace Assets.Scripts.UI
{
    public sealed class StrategicReportView : MonoBehaviour, IPointerClickHandler
    {
        private UnityManager manager;
        private Font font;
        private RectTransform content;
        private ScrollRect scroll;
        private Text heading;
        private Text metric;
        private Button[] tabs;
        private RawImage map;
        private MinimapCityOverlay cities;
        private MinimapArmyOverlay armies;
        private MinimapLocationOverlay locations;
        public ClanReportRow[] Rows { get; private set; }
        public double[] Values { get; private set; }
        public StrategicReportKind Kind { get; private set; }
        public ProductionManagementViewModel Production { get; private set; }

        public void Initialize(UnityManager owner, Font face, Action close)
        {
            manager = owner;
            font = face;
            gameObject.AddComponent<Image>().color = new Color32(128, 128, 128, 255);
            heading = Label(transform, "ReportHeading", "Reports", 28);
            // Expanded navigation occupies the left header; keep the title clear of it and Close.
            heading.rectTransform.anchorMin = Vector2.up;
            heading.rectTransform.anchorMax = Vector2.one;
            heading.rectTransform.offsetMin = new Vector2(500, -58);
            heading.rectTransform.offsetMax = new Vector2(-140, -16);
            heading.resizeTextForBestFit = true;
            heading.resizeTextMinSize = 16;
            heading.resizeTextMaxSize = 28;
            var exit = MakeButton(transform, "CloseReport", "Close", close);
            var exitRect = (RectTransform)exit.transform;
            exitRect.anchorMin = exitRect.anchorMax = exitRect.pivot = Vector2.one;
            exitRect.anchoredPosition = new Vector2(-20, -16);
            exitRect.sizeDelta = new Vector2(100, 44);
            tabs = new Button[Enum.GetValues(typeof(StrategicReportKind)).Length];
            for (int i = 0; i < tabs.Length; i++)
            {
                var kind = (StrategicReportKind)i;
                tabs[i] = MakeButton(transform, "Report" + kind, kind.ToString(), () => Show(kind));
                var tab = (RectTransform)tabs[i].transform;
                tab.anchorMin = new Vector2((float)i / tabs.Length, 1);
                tab.anchorMax = new Vector2((float)(i + 1) / tabs.Length, 1);
                tab.offsetMin = new Vector2(20, -116);
                tab.offsetMax = new Vector2(-8, -72);
            }
            metric = Label(transform, "ReportMetric", "", 16);
            var metricRect = metric.rectTransform;
            metricRect.anchorMin = new Vector2(0, 1);
            metricRect.anchorMax = Vector2.one;
            metricRect.offsetMin = new Vector2(20, -164);
            metricRect.offsetMax = new Vector2(-20, -122);

            var viewport = Rect(transform, "ReportRows");
            viewport.gameObject.AddComponent<Image>().color = new Color32(117, 117, 117, 255);
            viewport.gameObject.AddComponent<RectMask2D>();
            viewport.anchorMin = Vector2.zero;
            viewport.anchorMax = new Vector2(.62f, 1);
            viewport.offsetMin = new Vector2(20, 20);
            viewport.offsetMax = new Vector2(-22, -176);
            content = Rect(viewport, "ReportContent");
            content.anchorMin = Vector2.up;
            content.anchorMax = Vector2.one;
            content.pivot = Vector2.up;
            content.offsetMin = content.offsetMax = Vector2.zero;
            scroll = viewport.gameObject.AddComponent<ScrollRect>();
            scroll.viewport = viewport;
            scroll.content = content;
            scroll.horizontal = false;
            scroll.movementType = ScrollRect.MovementType.Clamped;
            scroll.scrollSensitivity = 35;
            var barRect = Rect(transform, "ReportScrollbar");
            barRect.anchorMin = new Vector2(.62f, 0);
            barRect.anchorMax = new Vector2(.62f, 1);
            barRect.offsetMin = new Vector2(-12, 20);
            barRect.offsetMax = new Vector2(2, -176);
            barRect.gameObject.AddComponent<Image>().color = new Color32(65, 65, 65, 255);
            var handle = Rect(barRect, "Handle");
            var handleImage = handle.gameObject.AddComponent<Image>();
            handleImage.color = new Color32(200, 200, 200, 255);
            var scrollbar = barRect.gameObject.AddComponent<Scrollbar>();
            scrollbar.handleRect = handle;
            scrollbar.targetGraphic = handleImage;
            scrollbar.direction = Scrollbar.Direction.BottomToTop;
            scroll.verticalScrollbar = scrollbar;
            scroll.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.AutoHide;

            var mapArea = Rect(transform, "ReportMapArea");
            mapArea.anchorMin = new Vector2(.62f, 0);
            mapArea.anchorMax = Vector2.one;
            mapArea.offsetMin = new Vector2(8, 20);
            mapArea.offsetMax = new Vector2(-20, -176);
            var mapRect = Rect(mapArea, "ReportMap");
            map = mapRect.gameObject.AddComponent<RawImage>();
            map.raycastTarget = false;
            var ratio = mapRect.gameObject.AddComponent<AspectRatioFitter>();
            ratio.aspectMode = AspectRatioFitter.AspectMode.FitInParent;
            cities = Rect(mapRect, "ReportCities").gameObject.AddComponent<MinimapCityOverlay>();
            armies = Rect(mapRect, "ReportArmies").gameObject.AddComponent<MinimapArmyOverlay>();
            locations = Rect(mapRect, "ReportLocations").gameObject.AddComponent<MinimapLocationOverlay>();
        }

        public void Open(StrategicReportKind kind)
        {
            gameObject.SetActive(true);
            Production = ProductionPanelViewModelBuilder.BuildManagement(Game.Current.GetCurrentPlayer());
            map.texture = UnityUtilities.GameObjectHardFind("Minimap").GetComponent<RawImage>().texture;
            map.GetComponent<AspectRatioFitter>().aspectRatio = (float)World.Current.Map.GetLength(0) / World.Current.Map.GetLength(1);
            var camera = GameObject.FindGameObjectWithTag("MinimapCamera").GetComponent<Camera>();
            cities.Bind(World.Current, camera, manager.WorldTilemap);
            armies.Bind(manager, camera);
            Render(StrategicReportData.Capture(Game.Current), kind);
        }

        public void Render(ClanReportRow[] rows, StrategicReportKind kind)
        {
            Rows = rows ?? throw new ArgumentNullException(nameof(rows));
            Show(kind);
        }

        public void Show(StrategicReportKind kind)
        {
            if (Rows == null) return;
            Kind = kind;
            cities.IncludeCity = null;
            cities.RouteDirections = null;
            locations.gameObject.SetActive(false);
            if (kind == StrategicReportKind.Production) { ShowProduction(); return; }
            if (kind == StrategicReportKind.Heroes || kind == StrategicReportKind.Ruins) { ShowLocations(kind); return; }
            Values = StrategicReportData.Values(Rows, kind);
            heading.text = kind == StrategicReportKind.Winning ? "Winning (estimate)" : kind.ToString();
            metric.text = kind == StrategicReportKind.Winning ? "City share 50%  /  Strength share 35%  /  Gold share 15%" :
                kind == StrategicReportKind.Armies ? "Living units by clan; map markers show occupied army tiles" :
                kind == StrategicReportKind.Cities ? "Owned cities by clan" : "Treasury by clan (gp)";
            for (int i = 0; i < tabs.Length; i++) tabs[i].image.color = i == (int)kind ? new Color32(226, 211, 152, 255) : new Color32(185, 185, 185, 255);
            cities.gameObject.SetActive(kind != StrategicReportKind.Armies);
            armies.gameObject.SetActive(kind == StrategicReportKind.Armies);
            if (kind == StrategicReportKind.Armies)
                armies.Bind(manager, GameObject.FindGameObjectWithTag("MinimapCamera").GetComponent<Camera>());
            cities.Refresh();
            foreach (Transform child in content) { child.gameObject.SetActive(false); Destroy(child.gameObject); }
            content.sizeDelta = new Vector2(0, Rows.Length * 52);
            double max = kind == StrategicReportKind.Winning ? 100 : Values.DefaultIfEmpty(0).Max();
            for (int i = 0; i < Rows.Length; i++)
            {
                var row = Rect(content, "ClanRow" + i);
                row.anchorMin = Vector2.up;
                row.anchorMax = Vector2.one;
                row.pivot = Vector2.up;
                row.sizeDelta = new Vector2(0, 52);
                row.anchoredPosition = new Vector2(0, -i * 52);
                var label = Label(row, "Clan", Rows[i].Name + (Rows[i].Eliminated ? " (out)" : ""), 18);
                Place(label.rectTransform, 8, 2, 154, 48);
                label.resizeTextForBestFit = true;
                label.resizeTextMinSize = 10;
                label.resizeTextMaxSize = 18;
                var value = Label(row, "Value", Values[i].ToString(kind == StrategicReportKind.Winning ? "F1" : "N0", CultureInfo.InvariantCulture), 18);
                value.alignment = TextAnchor.MiddleRight;
                value.rectTransform.anchorMin = value.rectTransform.anchorMax = value.rectTransform.pivot = Vector2.one;
                value.rectTransform.anchoredPosition = new Vector2(-8, -2);
                value.rectTransform.sizeDelta = new Vector2(120, 48);
                var track = Rect(row, "BarTrack");
                track.anchorMin = Vector2.zero;
                track.anchorMax = Vector2.one;
                track.offsetMin = new Vector2(170, 14);
                track.offsetMax = new Vector2(-136, -14);
                track.gameObject.AddComponent<Image>().color = new Color32(65, 65, 65, 255);
                var bar = Rect(track, "ClanBar");
                bar.anchorMax = new Vector2(max > 0 ? (float)(Values[i] / max) : 0, 1);
                bar.gameObject.AddComponent<Image>().color = MinimapCityOverlay.ResolveColor(Rows[i].Color);
            }
            scroll.verticalNormalizedPosition = 1;
        }

        private void ShowLocations(StrategicReportKind kind)
        {
            cities.gameObject.SetActive(false);
            armies.gameObject.SetActive(kind == StrategicReportKind.Heroes);
            locations.gameObject.SetActive(kind == StrategicReportKind.Ruins);
            heading.text = kind.ToString();
            for (int i = 0; i < tabs.Length; i++)
                tabs[i].image.color = i == (int)kind ? new Color32(226, 211, 152, 255) : new Color32(185, 185, 185, 255);
            foreach (Transform child in content) { child.gameObject.SetActive(false); Destroy(child.gameObject); }
            var camera = GameObject.FindGameObjectWithTag("MinimapCamera").GetComponent<Camera>();
            int count;
            if (kind == StrategicReportKind.Heroes)
            {
                var player = UnityManager.CompletedWinner() ?? Game.Current.GetCurrentPlayer();
                var heroes = StrategicReportData.Heroes(player);
                count = heroes.Length;
                armies.Bind(manager, camera, army => army is Wism.Client.MapObjects.Hero && army.Player == player);
                Values = new[] { (double)count };
                metric.text = player.Clan.DisplayName + " - " + count + " living heroes";
                for (int i = 0; i < count; i++)
                    LocationRow(i, heroes[i].DisplayName, $"({heroes[i].X}, {heroes[i].Y})\nMoves: {heroes[i].MovesRemaining}/{heroes[i].Moves}");
            }
            else
            {
                var ruins = StrategicReportData.Ruins(World.Current);
                count = ruins.Length;
                int searched = ruins.Count(location => location.Searched);
                Values = new[] { (double)(count - searched), searched };
                metric.text = $"Unsearched: {count - searched} / Searched: {searched}\nGold: unsearched / Hollow gray: searched";
                locations.Bind(manager, camera, ruins);
                for (int i = 0; i < count; i++)
                    LocationRow(i, ruins[i].DisplayName, $"({ruins[i].X}, {ruins[i].Y})\n" + (ruins[i].Searched ? "Searched" : "Unsearched"));
            }
            content.sizeDelta = new Vector2(0, Mathf.Max(1, count) * 72);
            if (count == 0) LocationRow(0, kind == StrategicReportKind.Heroes ? "No living heroes" : "No ruins", "");
            scroll.verticalNormalizedPosition = 1;
        }

        private void LocationRow(int index, string name, string state)
        {
            var row = Rect(content, "LocationRow" + index);
            row.anchorMin = Vector2.up;
            row.anchorMax = Vector2.one;
            row.pivot = Vector2.up;
            row.sizeDelta = new Vector2(0, 72);
            row.anchoredPosition = new Vector2(0, -index * 72);
            var label = Label(row, "LocationName", name, 18);
            label.rectTransform.anchorMin = Vector2.zero;
            label.rectTransform.anchorMax = new Vector2(.48f, 1);
            label.rectTransform.offsetMin = new Vector2(8, 4);
            label.rectTransform.offsetMax = new Vector2(-8, -4);
            var details = Label(row, "LocationState", state, 16);
            details.rectTransform.anchorMin = new Vector2(.48f, 0);
            details.rectTransform.anchorMax = Vector2.one;
            details.rectTransform.offsetMin = new Vector2(4, 4);
            details.rectTransform.offsetMax = new Vector2(-8, -4);
            foreach (var text in new[] { label, details })
            {
                text.supportRichText = false;
                text.resizeTextForBestFit = true;
                text.resizeTextMinSize = 10;
                text.resizeTextMaxSize = 18;
            }
        }

        private void ShowProduction()
        {
            if (Production == null) return;
            var owned = new System.Collections.Generic.HashSet<Wism.Client.MapObjects.City>(Production.Cities.Select(city => city.City));
            var routes = Production.Cities.SelectMany(city => city.OutgoingRoutes)
                .Where(route => route.SourceCity != route.DestinationCity && owned.Contains(route.DestinationCity)).ToArray();
            var inbound = new System.Collections.Generic.HashSet<Wism.Client.MapObjects.City>(routes.Select(route => route.DestinationCity));
            var outbound = new System.Collections.Generic.HashSet<Wism.Client.MapObjects.City>(routes.Select(route => route.SourceCity));
            cities.IncludeCity = city => owned.Contains(city);
            cities.RouteDirections = city => (inbound.Contains(city) ? 1 : 0) | (outbound.Contains(city) ? 2 : 0);
            cities.gameObject.SetActive(true);
            armies.gameObject.SetActive(false);
            cities.Refresh();
            Values = new[] { StrategicReportData.ProducingPercent(Production.Cities) };
            heading.text = "Production";
            metric.text = $"{Production.Cities.Count(city => !city.IsIdle)}/{Production.Cities.Count} cities producing ({Values[0]:F1}%)" +
                "\nWhite outline: inbound  /  Yellow outline: outbound";
            for (int i = 0; i < tabs.Length; i++) tabs[i].image.color = i == (int)Kind ? new Color32(226, 211, 152, 255) : new Color32(185, 185, 185, 255);
            foreach (Transform child in content) { child.gameObject.SetActive(false); Destroy(child.gameObject); }
            content.sizeDelta = new Vector2(0, Mathf.Max(1, Production.Cities.Count) * 88);
            if (Production.Cities.Count == 0)
            {
                var empty = Label(content, "NoProductionCities", "No owned cities", 18);
                Place(empty.rectTransform, 8, 8, 300, 44);
            }
            for (int i = 0; i < Production.Cities.Count; i++)
            {
                var city = Production.Cities[i];
                var row = Rect(content, "ProductionCity" + i);
                row.anchorMin = Vector2.up; row.anchorMax = Vector2.one; row.pivot = Vector2.up;
                row.sizeDelta = new Vector2(0, 88); row.anchoredPosition = new Vector2(0, -i * 88);
                var name = Label(row, "City", city.CityName, 18);
                Place(name.rectTransform, 8, 2, 154, 80);
                name.resizeTextForBestFit = true; name.resizeTextMinSize = 10; name.resizeTextMaxSize = 18;
                var destination = owned.Contains(city.CurrentDestinationCity) ? city.DestinationCityName : "Unavailable";
                var value = (city.IsIdle ? "Idle" : $"{city.CurrentArmyName} - {city.TurnsRemaining}t") +
                    $"\nTo: {destination}\nTransit: {city.IncomingSources.Sum(route => route.Deliveries.Count)} in / {city.OutgoingDeliveries.Count} out";
                var detail = Label(row, "ProductionState", value, 16);
                detail.rectTransform.anchorMin = Vector2.zero; detail.rectTransform.anchorMax = Vector2.one;
                detail.rectTransform.offsetMin = new Vector2(170, 4); detail.rectTransform.offsetMax = new Vector2(-8, -4);
                detail.resizeTextForBestFit = true; detail.resizeTextMinSize = 10; detail.resizeTextMaxSize = 16;
            }
            scroll.verticalNormalizedPosition = 1;
        }

        public void OnPointerClick(PointerEventData eventData) { }

        private Text Label(Transform parent, string name, string value, int size)
        {
            var text = WismUiFactory.CreateText(parent, name, value, size);
            text.font = font;
            text.color = Color.black;
            return text;
        }

        private Button MakeButton(Transform parent, string name, string label, Action action)
        {
            var button = WismUiFactory.CreateButton(parent, name, label, "reports." + name, "reports." + name);
            button.image.color = new Color32(185, 185, 185, 255);
            var colors = button.colors;
            colors.normalColor = Color.white;
            colors.highlightedColor = colors.selectedColor = new Color32(235, 225, 190, 255);
            button.colors = colors;
            var text = button.GetComponentInChildren<Text>();
            text.font = font;
            text.fontSize = 20;
            text.resizeTextForBestFit = true;
            text.resizeTextMinSize = 12;
            text.resizeTextMaxSize = 20;
            text.color = Color.black;
            button.onClick.AddListener(() => action());
            return button;
        }

        private static RectTransform Rect(Transform parent, string name)
        {
            var rect = new GameObject(name, typeof(RectTransform)).GetComponent<RectTransform>();
            rect.SetParent(parent, false);
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = rect.offsetMax = Vector2.zero;
            return rect;
        }

        private static void Place(RectTransform rect, float x, float y, float width, float height)
        {
            rect.anchorMin = rect.anchorMax = rect.pivot = Vector2.up;
            rect.anchoredPosition = new Vector2(x, -y);
            rect.sizeDelta = new Vector2(width, height);
        }
    }
}
