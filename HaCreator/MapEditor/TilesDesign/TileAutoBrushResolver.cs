using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace HaCreator.MapEditor.TilesDesign;

[Flags]
internal enum TileNeighbors : byte
{
    North = 1, NorthEast = 2, East = 4, SouthEast = 8,
    South = 16, SouthWest = 32, West = 64, NorthWest = 128
}

internal readonly record struct TilePiece(string Category, int Column, int Row);

internal static class TileAutoBrushResolver
{
    internal static readonly string[] Categories =
        ["bsc", "enH0", "enH1", "enV0", "enV1", "edU", "edD", "slLU", "slRU", "slLD", "slRD"];

    private static readonly Point[] Neighbors =
        [new(0, -1), new(1, -1), new(1, 0), new(1, 1), new(0, 1), new(-1, 1), new(-1, 0), new(-1, -1)];

    internal static TileNeighbors Mask(Point cell, Func<Point, bool> occupied)
    {
        int mask = 0;
        for (int i = 0; i < Neighbors.Length; i++)
            if (occupied(cell + Neighbors[i])) mask |= 1 << i;
        return (TileNeighbors)mask;
    }

    // Native edge sprites decorate a fill. Right and bottom origins sit on the next grid line.
    // A one-cell step can instead use a triangular sprite with its own fill.
    internal static IEnumerable<TilePiece> Resolve(TileNeighbors mask, IReadOnlySet<string> available, bool slopes)
    {
        bool Has(TileNeighbors n) => (mask & n) != 0;
        bool top = !Has(TileNeighbors.North), bottom = !Has(TileNeighbors.South);
        bool left = !Has(TileNeighbors.West), right = !Has(TileNeighbors.East);
        if (slopes && left != right && top != bottom)
        {
            string slope = top ? left ? "slLU" : "slRU" : left ? "slLD" : "slRD";
            var lowerNeighbor = top
                ? left ? TileNeighbors.SouthWest : TileNeighbors.SouthEast
                : left ? TileNeighbors.NorthWest : TileNeighbors.NorthEast;
            if (Has(lowerNeighbor) && available.Contains(slope))
            {
                yield return new(slope, left ? 1 : 0, top ? 1 : 0);
                yield break;
            }
        }

        bool placed = false;
        if (available.Contains("bsc"))
        {
            yield return new("bsc", 0, 0);
            placed = true;
        }
        if (top && available.Contains("enH0")) { yield return new("enH0", 0, 0); placed = true; }
        if (bottom && available.Contains("enH1")) { yield return new("enH1", 0, 1); placed = true; }
        if (left && available.Contains("enV0")) { yield return new("enV0", 0, 0); placed = true; }
        if (right && available.Contains("enV1")) { yield return new("enV1", 1, 0); placed = true; }
        if (top && available.Contains("edU"))
        {
            if (left) { yield return new("edU", 0, 0); placed = true; }
            if (right) { yield return new("edU", 1, 0); placed = true; }
        }
        if (bottom && available.Contains("edD"))
        {
            if (left) { yield return new("edD", 0, 1); placed = true; }
            if (right) { yield return new("edD", 1, 1); placed = true; }
        }
        if (!placed)
            foreach (string category in Categories)
                if (available.Contains(category))
                {
                    yield return new(category, 0, 0);
                    yield break;
                }
    }
}
