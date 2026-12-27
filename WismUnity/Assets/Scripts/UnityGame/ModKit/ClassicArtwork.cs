using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using Wism.ModKit.Warlords;
using MapTile = UnityEngine.Tilemaps.Tile;

namespace Assets.Scripts.UnityGame.ModKit
{
    // The DOS display has non-square pixels. Double scanlines before creating full-rect sprites.
    internal static class ClassicArtwork
    {
        static readonly string[] Clans = { "Sirians", "StormGiants", "GreyDwarves", "OrcsOfKor",
            "Elvallie", "Selentines", "HorseLords", "LordBane" };
        static readonly string[] Units = { "GiantWarriors", "HeavyInfantry", "LightInfantry", "DwarvenLegion",
            "Cavalry", "Navy", "ElvenArchers", "WolfRiders", "Pegasus", "Griffins", "Wizards", "Undead",
            "Dragons", "Demons", "Devils", "Hero" };
        // The standard sheets use a different index order from the EGA alternatives.
        // Values are already display RGB. Only army index zero is a transparent mask.
        static readonly int[] Colors = { 0x000000, 0xf7f7f7, 0x969696, 0x757575, 0x555555, 0x000000,
            0x965500, 0x653400, 0x0086c7, 0x0055c7, 0x006500, 0x288628, 0x559655, 0xc70000, 0xc78600, 0xc7c700 };
        static readonly Dictionary<int, MapTile> Tiles = new Dictionary<int, MapTile>();
        internal static bool Active => scenery != null;
        static Texture2D scenery;
        static Sprite[,] castles;

        internal static void Reset()
        {
            foreach (var tile in Tiles.Values)
            {
                UnityEngine.Object.Destroy(tile.sprite);
                UnityEngine.Object.Destroy(tile);
            }
            Tiles.Clear();
            scenery = null;
            castles = null;
        }

        internal static void Verify(string root)
        {
            Read(root, IndexedSheet.Armies);
            Read(root, IndexedSheet.Scenery);
        }

        static byte[] Read(string root, string name)
        {
            var file = new FileInfo(Path.Combine(root, IndexedSheet.RelativePath(name)));
            if (!file.Exists || file.Length != IndexedSheet.Width * IndexedSheet.Height)
                throw new InvalidDataException("Missing or incomplete Classic artwork. Verify and import again.");
            var data = File.ReadAllBytes(file.FullName);
            IndexedSheet.Verify(name, data);
            return data;
        }

        static Texture2D Texture(string root, string name)
        {
            var pixels = Read(root, name);
            const int w = IndexedSheet.Width, h = IndexedSheet.Height;
            var rgba = new Color32[w * h * 2];
            for (var i = 0; i < pixels.Length; i++)
            {
                var index = pixels[i];
                var value = Colors[index];
                var alpha = name == IndexedSheet.Armies && index == 0 ? 0 : 255;
                var pos = (h - 1 - i / w) * 2 * w + i % w;
                rgba[pos] = rgba[pos + w] = new Color32((byte)(value >> 16), (byte)(value >> 8), (byte)value, (byte)alpha);
            }
            var texture = new Texture2D(w, 2 * h, TextureFormat.RGBA32, false)
                { name = name, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
            texture.SetPixels32(rgba);
            texture.Apply(false, true);
            return texture;
        }

        static Sprite Cut(Texture2D source, string key, int x, int y, int w = 40, int h = 20)
        {
            var rect = new Rect(x, source.height - 2 * (y + h), w, 2 * h);
            var sprite = Sprite.Create(source, rect, new Vector2(.5f, .5f), 40, 0, SpriteMeshType.FullRect);
            sprite.name = key;
            return sprite;
        }

        internal static void Load(string root, Dictionary<string, Sprite> sprites, List<Texture2D> textures)
        {
            var armies = Texture(root, IndexedSheet.Armies);
            textures.Add(armies);
            scenery = Texture(root, IndexedSheet.Scenery);
            textures.Add(scenery);
            for (int row = 0; row < Clans.Length; row++)
            for (int column = 0; column < Units.Length; column++)
            {
                var key = $"army/{Clans[row]}/{Units[column]}";
                sprites[key] = Cut(armies, key, column * 32, row * 14, 32, 14);
            }

            castles = new Sprite[9, 4];
            for (int i = 0; i < 9; i++)
            for (int part = 0; part < 4; part++)
            {
                var key = $"city/{(i == 0 ? "Neutral" : Clans[i - 1])}/{part}";
                var x = (i % 7) * 80 + part % 2 * 40;
                var y = 120 + i / 7 * 40 + part / 2 * 20;
                castles[i, part] = sprites[key] = Cut(scenery, key, x, y);
            }
        }

        internal static Sprite Castle(string name, int quadrant, Sprite fallback)
        {
            if (castles == null) return fallback;
            if (name.IndexOf("neutral", StringComparison.OrdinalIgnoreCase) >= 0) return castles[0, quadrant];
            for (var i = 0; i < Clans.Length; i++)
                if (name.IndexOf(Clans[i], StringComparison.OrdinalIgnoreCase) >= 0) return castles[i + 1, quadrant];
            return fallback;
        }

        internal static MapTile Site(string word, string terrain)
        {
            int index = terrain == "Temple" ? 11 : word == "0x8C07" ? 12 : 10;
            if (Tiles.TryGetValue(index, out var site)) return site;
            site = ScriptableObject.CreateInstance<MapTile>();
            site.name = terrain + "-" + index;
            site.sprite = Cut(scenery, "location/" + index, index * 40, 0);
            site.colliderType = MapTile.ColliderType.None;
            Tiles.Add(index, site);
            return site;
        }

        // NESW connections, indexed by N=1, E=2, S=4, W=8. Only structural markers
        // lack a native road variant. Keep the source variant on ordinary cells.
        static readonly int[] RoadVariants = { -1, 28, 27, 23, 26, 15, 24, 20, 25, 22, 14, 19, 21, 18, 17, 16 };

        internal static int RoadVariant(Wism.Client.Core.Tile[,] grid, int x, int y)
        {
            bool Connects(int i, int j)
            {
                if (i < 0 || j < 0 || i >= grid.GetLength(0) || j >= grid.GetLength(1)) return false;
                var kind = grid[i, j].Terrain.ShortName;
                return kind == "Road" || kind == "Bridge";
            }
            int mask = (Connects(x, y + 1) ? 1 : 0) | (Connects(x + 1, y) ? 2 : 0)
                | (Connects(x, y - 1) ? 4 : 0) | (Connects(x - 1, y) ? 8 : 0);
            return RoadVariants[mask];
        }

        // Each family begins a new row. At the bottom, the vertical bridge occupies
        // a single column, with both horizontal halves immediately to its right.
        internal static Vector2Int SceneryOrigin(int index)
        {
            if (index >= 9 && index <= 13) return new Vector2Int(index * 40, 0);
            if (index >= 14 && index <= 28) return new Vector2Int((index - 14) * 40, 20);
            if (index >= 29 && index <= 42) return new Vector2Int((index - 29) * 40, 40);
            if (index >= 43 && index <= 56) return new Vector2Int((index - 43) * 40, 60);
            if (index >= 57 && index <= 70) return new Vector2Int((index - 57) * 40, 80);
            if (index >= 71 && index <= 85) return new Vector2Int((index - 71) * 40, 100);
            switch (index)
            {
                case 122: return new Vector2Int(160, 160);
                case 123: return new Vector2Int(160, 180);
                case 124: return new Vector2Int(200, 160);
                case 125: return new Vector2Int(240, 160);
                default: throw new ArgumentOutOfRangeException(nameof(index));
            }
        }

        internal static MapTile Terrain(string word, string terrain, int roadVariant)
        {
            if (scenery == null || word == null || word.Length != 6 || !word.StartsWith("0x", StringComparison.Ordinal) ||
                !ushort.TryParse(word.Substring(2), System.Globalization.NumberStyles.HexNumber,
                    System.Globalization.CultureInfo.InvariantCulture, out var raw)) return null;
            var index = raw == 0 || raw == 0x8007 ? 9 : (raw >> 8) - 128;
            // City and site records own their positions. Source footprints are grass beneath them.
            if (raw == 0x8a07 || raw == 0x8b07 || raw == 0x8c07 ||
                ((raw & 255) == 0x27 && index >= 86 && index <= 121)) index = 9;
            else if (raw == 0x8117)
            {
                // Ownership and razing are drawn separately. Older packs used inferred ground.
                switch (terrain)
                {
                    case "Tower":
                    case "Grass": index = 9; break;
                    case "Forest": index = 50; break;
                    case "Hill": index = 64; break;
                    case "Water": index = 36; break;
                    case "Road" when roadVariant >= 0: index = roadVariant; break;
                    default: return null;
                }
            }
            else if (raw != 0 && ((raw & 255) != 7 || index < 9 || (index > 85 && (index < 122 || index > 125)))) return null;
            if (Tiles.TryGetValue(index, out var tile)) return tile;
            tile = ScriptableObject.CreateInstance<MapTile>();
            tile.name = terrain + "-" + index;
            var origin = SceneryOrigin(index);
            tile.sprite = Cut(scenery, "terrain/" + tile.name, origin.x, origin.y);
            tile.colliderType = MapTile.ColliderType.None;
            Tiles.Add(index, tile);
            return tile;
        }
    }
}
