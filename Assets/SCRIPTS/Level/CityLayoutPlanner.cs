using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Lays city blocks (square, one grid cell each, entrances centred on their sides) out as a compact grid of
/// intersecting roads: a blob of cells is grown, joined by a random spanning tree plus extra links (loops, so the map is
/// not linear), then each cell gets a pool block whose rotated entrances match its links exactly. The spawn block is
/// attached last on the outskirts with a single link.
/// </summary>
public static class CityLayoutPlanner
{
    private static readonly Vector2Int[] Steps =
    {
        new Vector2Int(-1, 0), // West
        new Vector2Int(0, -1), // South
        new Vector2Int(1, 0),  // East
        new Vector2Int(0, 1)   // North
    };

    /// <summary>Grid step of a side (West, South, East, North).</summary>
    public static Vector2Int Step(BlockSide side) => Steps[(int)side];

    /// <summary>Entrance sides of <paramref name="block"/> after <paramref name="quarterTurns"/> clockwise turns.</summary>
    public static BlockSides RotatedSides(StreetBlock block, int quarterTurns)
    {
        BlockSides sides = BlockSides.None;
        foreach (StreetBlockEntrance entrance in block.Entrances)
            sides |= MapLayoutPlanner.Rotate(entrance.Side, quarterTurns).ToFlag();
        return sides;
    }

    /// <summary>
    /// Plans <paramref name="blockCount"/> street blocks plus one spawn block. <paramref name="extraLinkChance"/> is the chance
    /// that two touching blocks not joined by the spanning tree still get a road between them.
    /// </summary>
    public static bool TryPlan(IEnumerable<StreetBlock> connectors, IEnumerable<StreetBlock> endCaps, IEnumerable<StreetBlock> spawnBlocks,
        int blockCount, int seed, float extraLinkChance, out List<MapBlockPlacement> layout, out string error)
    {
        layout = null;
        List<StreetBlock> connectorPool = Collect(connectors);
        List<StreetBlock> capPool = Collect(endCaps);
        List<StreetBlock> spawnPool = Collect(spawnBlocks);
        if (!Validate(connectorPool, capPool, spawnPool, blockCount, out float cellSize, out error))
            return false;

        var random = new System.Random(seed);
        var cells = GrowBlob(blockCount, random);
        var links = new Dictionary<Vector2Int, BlockSides>();
        foreach (Vector2Int cell in cells)
            links[cell] = BlockSides.None;
        LinkCells(cells, links, Mathf.Clamp01(extraLinkChance), random);

        Vector2Int spawnCell = PickSpawnCell(cells, links, random, out BlockSide spawnSide);
        links[spawnCell] = spawnSide.ToFlag();
        links[spawnCell + Step(spawnSide)] |= spawnSide.Opposite().ToFlag();

        layout = new List<MapBlockPlacement>(cells.Count + 1);
        foreach (Vector2Int cell in cells)
        {
            BlockSides sides = links[cell];
            bool endCap = CountSides(sides) == 1;
            List<StreetBlock> primary = endCap ? capPool : connectorPool;
            List<StreetBlock> fallback = endCap ? connectorPool : capPool;
            if (!TryMatch(primary, sides, random, out StreetBlock prefab, out int turns) &&
                !TryMatch(fallback, sides, random, out prefab, out turns))
            {
                layout = null;
                error = $"No city block in the Connector/End Cap pools has entrances that can be turned to exactly {sides}. " +
                    "City maps need a dead end (1), straight (2 opposite), corner (2 adjacent), T (3) and crossroads (4) block.";
                return false;
            }
            layout.Add(new MapBlockPlacement(prefab, endCap ? MapBlockRole.EndCap : MapBlockRole.Connector,
                new Vector3(cell.x * cellSize, 0f, cell.y * cellSize), turns));
        }
        if (!TryMatch(spawnPool, links[spawnCell], random, out StreetBlock spawn, out int spawnTurns))
        {
            layout = null;
            error = "MapManager's Spawn Blocks pool needs a city block with exactly one entrance.";
            return false;
        }
        layout.Add(new MapBlockPlacement(spawn, MapBlockRole.Spawn, new Vector3(spawnCell.x * cellSize, 0f, spawnCell.y * cellSize), spawnTurns));
        error = null;
        return true;
    }

    private static List<StreetBlock> Collect(IEnumerable<StreetBlock> pool)
    {
        var result = new List<StreetBlock>();
        if (pool == null)
            return result;
        foreach (StreetBlock block in pool)
        {
            if (block != null && !result.Contains(block))
                result.Add(block);
        }
        return result;
    }

    private static bool Validate(List<StreetBlock> connectors, List<StreetBlock> caps, List<StreetBlock> spawns, int blockCount,
        out float cellSize, out string error)
    {
        cellSize = 0f;
        error = null;
        if (blockCount < 1)
            error = "A city map needs at least one street block besides the spawn block.";
        else if (connectors.Count == 0)
            error = "MapManager needs city blocks in its Connector Blocks pool.";
        else if (spawns.Count == 0)
            error = "MapManager needs a single-entrance city block in its Spawn Blocks pool.";
        if (error != null)
            return false;

        var all = new List<StreetBlock>(connectors);
        all.AddRange(caps);
        all.AddRange(spawns);
        foreach (StreetBlock block in all)
        {
            Vector2 size = block.Size;
            if (block.SizeInCells != Vector2Int.one || Mathf.Abs(size.x - size.y) > 0.01f || size.x <= 0f)
            {
                error = $"City block '{block.name}' must be a generated square block of exactly one grid cell (use the City Block Generator).";
                return false;
            }
            if (cellSize == 0f)
                cellSize = size.x;
            else if (Mathf.Abs(cellSize - size.x) > 0.01f)
            {
                error = $"City block '{block.name}' is {size.x:0.##} m wide but other city blocks are {cellSize:0.##} m; every city block must be the same size.";
                return false;
            }
            foreach (StreetBlockEntrance entrance in block.Entrances)
            {
                Vector3 expected = entrance.Side.Outward() * (size.x * 0.5f);
                if (Vector2.Distance(new Vector2(entrance.LocalCenter.x, entrance.LocalCenter.z), new Vector2(expected.x, expected.z)) > 0.05f)
                {
                    error = $"City block '{block.name}' has an off-centre {entrance.Side} entrance; city entrances must be centred.";
                    return false;
                }
            }
        }
        return true;
    }

    /// <summary>Grows a compact blob: frontier cells with more filled neighbours are much more likely to be picked.</summary>
    private static List<Vector2Int> GrowBlob(int count, System.Random random)
    {
        var cells = new List<Vector2Int> { Vector2Int.zero };
        var filled = new HashSet<Vector2Int> { Vector2Int.zero };
        var frontier = new List<Vector2Int>();
        var weights = new List<int>();
        while (cells.Count < count)
        {
            frontier.Clear();
            weights.Clear();
            var seen = new HashSet<Vector2Int>();
            foreach (Vector2Int cell in cells)
            {
                foreach (Vector2Int step in Steps)
                {
                    Vector2Int next = cell + step;
                    if (filled.Contains(next) || !seen.Add(next))
                        continue;
                    int around = 0;
                    foreach (Vector2Int s in Steps)
                        around += filled.Contains(next + s) ? 1 : 0;
                    frontier.Add(next);
                    weights.Add(around * around * around);
                }
            }
            int total = 0;
            foreach (int w in weights)
                total += w;
            int roll = random.Next(total);
            int pick = 0;
            for (; pick < weights.Count - 1; pick++)
            {
                roll -= weights[pick];
                if (roll < 0)
                    break;
            }
            cells.Add(frontier[pick]);
            filled.Add(frontier[pick]);
        }
        return cells;
    }

    /// <summary>Random spanning tree (so every block is reachable) plus extra links between touching cells (loops).</summary>
    private static void LinkCells(List<Vector2Int> cells, Dictionary<Vector2Int, BlockSides> links, float extraChance, System.Random random)
    {
        var edges = new List<(Vector2Int a, BlockSide side)>();
        foreach (Vector2Int cell in cells)
        {
            if (links.ContainsKey(cell + Step(BlockSide.East)))
                edges.Add((cell, BlockSide.East));
            if (links.ContainsKey(cell + Step(BlockSide.North)))
                edges.Add((cell, BlockSide.North));
        }
        for (int i = edges.Count - 1; i > 0; i--)
        {
            int j = random.Next(i + 1);
            (edges[i], edges[j]) = (edges[j], edges[i]);
        }

        var parent = new Dictionary<Vector2Int, Vector2Int>();
        foreach (Vector2Int cell in cells)
            parent[cell] = cell;
        Vector2Int Find(Vector2Int c)
        {
            while (parent[c] != c)
                c = parent[c] = parent[parent[c]];
            return c;
        }

        var extras = new List<(Vector2Int a, BlockSide side)>();
        foreach ((Vector2Int a, BlockSide side) edge in edges)
        {
            Vector2Int b = edge.a + Step(edge.side);
            Vector2Int ra = Find(edge.a), rb = Find(b);
            if (ra == rb)
            {
                extras.Add(edge);
                continue;
            }
            parent[ra] = rb;
            Link(links, edge.a, edge.side);
        }
        foreach ((Vector2Int a, BlockSide side) edge in extras)
        {
            if (random.NextDouble() < extraChance)
                Link(links, edge.a, edge.side);
        }
    }

    private static void Link(Dictionary<Vector2Int, BlockSides> links, Vector2Int a, BlockSide side)
    {
        links[a] |= side.ToFlag();
        links[a + Step(side)] |= side.Opposite().ToFlag();
    }

    /// <summary>Empty cell touching the blob, as far from its centre as possible and preferably touching only one block.</summary>
    private static Vector2Int PickSpawnCell(List<Vector2Int> cells, Dictionary<Vector2Int, BlockSides> links, System.Random random, out BlockSide side)
    {
        Vector2 centre = Vector2.zero;
        foreach (Vector2Int cell in cells)
            centre += cell;
        centre /= cells.Count;

        float best = float.MinValue;
        Vector2Int bestCell = default;
        var bestSides = new List<BlockSide>();
        foreach (Vector2Int cell in cells)
        {
            foreach (BlockSide outward in BlockSideUtility.All)
            {
                Vector2Int candidate = cell + Step(outward);
                if (links.ContainsKey(candidate))
                    continue;
                var touching = new List<BlockSide>();
                foreach (BlockSide s in BlockSideUtility.All)
                {
                    if (links.ContainsKey(candidate + Step(s)))
                        touching.Add(s);
                }
                float score = Vector2.Distance(candidate, centre) - 2f * (touching.Count - 1) + (float)random.NextDouble() * 0.5f;
                if (score > best)
                {
                    best = score;
                    bestCell = candidate;
                    bestSides = touching;
                }
            }
        }
        side = bestSides[random.Next(bestSides.Count)];
        return bestCell;
    }

    private static int CountSides(BlockSides sides)
    {
        int count = 0;
        foreach (BlockSide side in BlockSideUtility.All)
            count += (sides & side.ToFlag()) != 0 ? 1 : 0;
        return count;
    }

    private static bool TryMatch(List<StreetBlock> pool, BlockSides sides, System.Random random, out StreetBlock prefab, out int turns)
    {
        var matches = new List<(StreetBlock block, int turns)>();
        foreach (StreetBlock block in pool)
        {
            for (int t = 0; t < 4; t++)
            {
                if (RotatedSides(block, t) == sides)
                    matches.Add((block, t));
            }
        }
        if (matches.Count == 0)
        {
            prefab = null;
            turns = 0;
            return false;
        }
        (prefab, turns) = matches[random.Next(matches.Count)];
        return true;
    }
}
