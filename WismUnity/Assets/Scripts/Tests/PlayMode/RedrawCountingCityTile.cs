using Assets.Scripts.Tiles;
using UnityEngine;
using UnityEngine.Tilemaps;

// Test-only asset: count actual tile data evaluation, not elapsed time.
public sealed class RedrawCountingCityTile : CityTile
{
    public int DataCalls { get; set; }

    public override void GetTileData(Vector3Int position, ITilemap tilemap, ref TileData data)
    {
        DataCalls++;
        base.GetTileData(position, tilemap, ref data);
    }
}
