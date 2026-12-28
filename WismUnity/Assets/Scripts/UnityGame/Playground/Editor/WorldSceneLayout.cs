using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace WismUnity.Playground
{
    /// <summary>Checks game-coordinate cells before opening an editor scene.</summary>
    public static class WorldSceneLayout
    {
        public static void Validate(IReadOnlyList<JObject> tiles, IReadOnlyList<JObject> cities,
            IReadOnlyList<JObject> sites, int width, int height)
        {
            var cells = new Dictionary<(int x, int y), string>();
            (int x, int y) Point(JObject item) => (item.Value<int?>("X") ??
                throw new InvalidDataException("Missing X"), item.Value<int?>("Y") ??
                throw new InvalidDataException("Missing Y"));
            if (width <= 0 || height <= 0 || (long)width * height != tiles.Count)
                throw new InvalidDataException("Expected a complete rectangular map.");
            foreach (var tile in tiles)
            {
                var p = Point(tile);
                if (p.x < 0 || p.y < 0 || p.x >= width || p.y >= height || cells.ContainsKey(p))
                    throw new InvalidDataException("Invalid game cell " + p);
                cells.Add(p, tile.Value<string>("TerrainShortName") ?? throw new InvalidDataException("Missing terrain"));
            }
            foreach (var records in new[] { cities, sites })
            {
                var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var item in records)
                {
                    var id = item.Value<string>("ShortName");
                    if (string.IsNullOrWhiteSpace(id) || !ids.Add(id))
                        throw new InvalidDataException("Missing or duplicated marker identifier.");
                }
            }
            var claimed = new HashSet<(int x, int y)>();
            foreach (var city in cities)
            {
                var p = Point(city);
                foreach (var q in new[] { p, (p.x + 1, p.y), (p.x, p.y - 1), (p.x + 1, p.y - 1) })
                    if (!cells.TryGetValue(q, out var terrain) || terrain != "Castle" || !claimed.Add(q))
                        throw new InvalidDataException("Invalid city footprint at " + q);
            }
            if (claimed.Count != cells.Values.Count(v => v == "Castle"))
                throw new InvalidDataException("A castle cell has no matching city.");
            foreach (var site in sites)
                if (!cells.TryGetValue(Point(site), out var cell) || cell == "Tower" || !claimed.Add(Point(site)))
                    throw new InvalidDataException("Invalid site cell " + Point(site));
        }
    }
}
