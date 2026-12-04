using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

public sealed class CityMapTests
{
    private const string BlockFolder = "Assets/PREFABS/CityBlocks";
    private const string CityScene = "Assets/Scenes/City.unity";

    private static IEnumerable<GameObject> BlockPrefabs() =>
        AssetDatabase.FindAssets("t:Prefab", new[] { BlockFolder })
            .Select(guid => AssetDatabase.LoadAssetAtPath<GameObject>(AssetDatabase.GUIDToAssetPath(guid)));

    [Test]
    public void RoadIsFourLanesWithFacingInnerLanesAndAPlainCentreWhereItTurns()
    {
        const int n = 20;
        // North-south straight: Outside, Inside 180, Inside 0, Outside across X, lanes run through the centre.
        BlockSides straight = BlockSides.North | BlockSides.South;
        bool[] expectedInside = { false, true, true, false };
        float[] expectedYaw = { 0f, 180f, 0f, 0f };
        for (int lane = 0; lane < 4; lane++)
        {
            foreach (int z in new[] { 0, 9, 10, n - 1 })
            {
                Assert.That(CityBlockBuilder.TryGetRoadTile(n, straight, 8 + lane, z, out bool inside, out float yaw), Is.True);
                Assert.That(inside, Is.EqualTo(expectedInside[lane]), $"lane {lane} z {z}");
                if (inside)
                    Assert.That(yaw, Is.EqualTo(expectedYaw[lane]));
            }
        }
        Assert.That(CityBlockBuilder.TryGetRoadTile(n, straight, 7, 5, out _, out _), Is.False, "Pavement beside the road.");
        Assert.That(CityBlockBuilder.TryGetRoadTile(n, straight, 12, 5, out _, out _), Is.False);

        // A corner turns through a 4x4 Road Outside centre and has no road on its closed sides.
        BlockSides corner = BlockSides.West | BlockSides.South;
        for (int x = 8; x < 12; x++)
            for (int z = 8; z < 12; z++)
            {
                Assert.That(CityBlockBuilder.TryGetRoadTile(n, corner, x, z, out bool inside, out _), Is.True);
                Assert.That(inside, Is.False, "The turning centre is plain Road Outside.");
            }
        Assert.That(CityBlockBuilder.TryGetRoadTile(n, corner, 0, 9, out _, out _), Is.True, "Road to the west entrance.");
        Assert.That(CityBlockBuilder.TryGetRoadTile(n, corner, 9, 0, out _, out _), Is.True, "Road to the south entrance.");
        Assert.That(CityBlockBuilder.TryGetRoadTile(n, corner, n - 1, 9, out _, out _), Is.False, "No road to the closed east side.");
        Assert.That(CityBlockBuilder.TryGetRoadTile(n, corner, 9, n - 1, out _, out _), Is.False);
    }

    [Test]
    public void CityBlockEntrancesAreFourTilesWideAndExactlyCentred()
    {
        int checkedBlocks = 0;
        foreach (GameObject prefab in BlockPrefabs())
        {
            StreetBlock block = prefab.GetComponent<StreetBlock>();
            Assert.That(block, Is.Not.Null, prefab.name);
            Assert.That(block.GetComponentsInChildren<EntranceObstacle>(true), Is.Empty, $"{prefab.name}: city blocks have no gates.");
            Vector2 half = block.Size * 0.5f;
            foreach (StreetBlockEntrance entrance in block.Entrances)
            {
                Assert.That(entrance.Width, Is.EqualTo(CityBlockGenerator.RoadWidthTiles * block.TileSize.x).Within(0.01f), prefab.name);
                bool alongX = entrance.Side == BlockSide.North || entrance.Side == BlockSide.South;
                float along = alongX ? entrance.LocalCenter.x : entrance.LocalCenter.z;
                float across = alongX ? entrance.LocalCenter.z : entrance.LocalCenter.x;
                Assert.That(along, Is.EqualTo(0f).Within(0.01f), $"{prefab.name} {entrance.Side}: centred.");
                Assert.That(Mathf.Abs(across), Is.EqualTo(alongX ? half.y : half.x).Within(0.01f), $"{prefab.name} {entrance.Side}: on the edge.");
            }
            checkedBlocks++;
        }
        Assert.That(checkedBlocks, Is.GreaterThanOrEqualTo(10));
    }

    [Test]
    public void CityBuildingsStayOffTheRoad()
    {
        foreach (GameObject prefab in BlockPrefabs())
        {
            StreetBlock block = prefab.GetComponent<StreetBlock>();
            BlockSides sides = BlockSides.None;
            foreach (StreetBlockEntrance entrance in block.Entrances)
                sides |= entrance.Side.ToFlag();
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
            try
            {
                instance.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
                Transform buildings = instance.transform.Find("Generated/Buildings");
                Assert.That(buildings, Is.Not.Null, prefab.name);
                Assert.That(buildings.childCount, Is.GreaterThan(0), $"{prefab.name} has buildings.");
                int n = block.SizeInTiles.x;
                float tile = block.TileSize.x;
                float half = n * tile * 0.5f;
                foreach (Renderer renderer in buildings.GetComponentsInChildren<Renderer>())
                {
                    Bounds b = renderer.bounds;
                    Assert.That(b.min.x >= -half - 0.05f && b.max.x <= half + 0.05f && b.min.z >= -half - 0.05f && b.max.z <= half + 0.05f,
                        Is.True, $"{prefab.name}: {renderer.name} stays inside the block.");
                    for (int x = 0; x < n; x++)
                        for (int z = 0; z < n; z++)
                        {
                            if (!CityBlockBuilder.TryGetRoadTile(n, sides, x, z, out _, out _))
                                continue;
                            var road = Rect.MinMaxRect(-half + x * tile + 0.05f, -half + z * tile + 0.05f,
                                -half + (x + 1) * tile - 0.05f, -half + (z + 1) * tile - 0.05f);
                            bool overlaps = b.min.x < road.xMax && b.max.x > road.xMin && b.min.z < road.yMax && b.max.z > road.yMin;
                            Assert.That(overlaps, Is.False, $"{prefab.name}: {renderer.name} covers road tile {x},{z}.");
                        }
                }
            }
            finally
            {
                Object.DestroyImmediate(instance);
            }
        }
    }

    [Test]
    public void CityMapsAreConnectedWithJunctionsAndWallsOnlyOnTheOuterEdge()
    {
        Scene scene = EditorSceneManager.OpenScene(CityScene, OpenSceneMode.Additive);
        try
        {
            MapManager manager = scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<MapManager>(true)).Single();
            Assert.That(manager.LayoutType, Is.EqualTo(MapLayoutType.City));
            bool anyLoop = false;
            for (int seed = 1; seed <= 4; seed++)
            {
                Assert.That(manager.Build(seed), Is.True, $"seed {seed}");
                Assert.That(manager.IsCityLayout, Is.True);
                Assert.That(manager.CityWallCount, Is.GreaterThan(0), "The city is walled in.");
                anyLoop |= manager.LoopCount > 0;

                var blocks = Enumerable.Range(0, manager.BlockCount).Select(manager.GetBlock).ToList();
                Assert.That(blocks.Count(block => block.Entrances.Count >= 3), Is.GreaterThanOrEqualTo(2), $"seed {seed}: the city has junctions.");
                Assert.That(blocks.SelectMany(block => block.GetComponentsInChildren<EntranceObstacle>(true)), Is.Empty, "No gates in the city.");

                var entrances = blocks.SelectMany(block => block.Entrances.Select(e => (block, point: block.transform.TransformPoint(e.LocalCenter)))).ToList();
                foreach (var (block, point) in entrances)
                    Assert.That(entrances.Any(other => other.block != block && Vector3.Distance(other.point, point) < 0.1f), Is.True,
                        $"seed {seed}: {block.name}'s entrance at {point} leads into another block.");

                string cornerName = manager.CityWallCornerPrefab != null ? manager.CityWallCornerPrefab.name : null;
                foreach (StreetBlock block in blocks)
                {
                    Transform walls = block.transform.Find("Generated/" + MapManager.CityWallsName);
                    if (walls == null)
                        continue;
                    foreach (Renderer wall in walls.GetComponentsInChildren<Renderer>())
                    {
                        // Inner corner pieces sit where three blocks meet; they are checked against block corners below.
                        if (wall.GetComponentsInParent<Transform>().Any(t => t.name == cornerName))
                            continue;
                        Vector3 centre = wall.bounds.center;
                        Assert.That(blocks.Any(other => other != block && other.ContainsXZ(centre, 0.5f)), Is.False,
                            $"seed {seed}: {block.name} has a wall between it and a neighbouring block.");
                    }
                }

                Assert.That(manager.CityWallCornerPrefab, Is.Not.Null, "City assigns a corner-walls block.");
                var cornerPieces = blocks.SelectMany(block => block.GetComponentsInChildren<Transform>(true))
                    .Where(t => t.name == manager.CityWallCornerPrefab.name).ToList();
                Assert.That(cornerPieces.Count, Is.EqualTo(manager.CityWallCornerCount));
                Assert.That(manager.CityWallCornerCount, Is.GreaterThanOrEqualTo(4), $"seed {seed}: the map's corners are capped.");
                foreach (Transform piece in cornerPieces)
                {
                    StreetBlock owner = piece.GetComponentInParent<StreetBlock>();
                    Vector3 local = owner.transform.InverseTransformPoint(piece.GetComponentInChildren<Renderer>().bounds.center);
                    float h = owner.Size.x * 0.5f;
                    Assert.That(Mathf.Abs(Mathf.Abs(local.x) - h) < 0.6f && Mathf.Abs(Mathf.Abs(local.z) - h) < 0.6f, Is.True,
                        $"seed {seed}: corner piece in {owner.name} sits at a block corner (local {local}).");
                }
                foreach (StreetBlock block in blocks)
                {
                    Vector3 c = block.transform.position;
                    float half = block.Size.x * 0.5f;
                    foreach (float dx in new[] { -1f, 1f })
                        foreach (float dz in new[] { -1f, 1f })
                        {
                            bool openX = !blocks.Any(o => o.ContainsXZ(c + new Vector3(dx * (half + 1f), 0f, 0f), 0f));
                            bool openZ = !blocks.Any(o => o.ContainsXZ(c + new Vector3(0f, 0f, dz * (half + 1f)), 0f));
                            if (!openX || !openZ)
                                continue;
                            Vector3 corner = c + new Vector3(dx * half, 0f, dz * half);
                            Assert.That(cornerPieces.Any(piece =>
                            {
                                Vector3 p = piece.GetComponentInChildren<Renderer>().bounds.center;
                                return new Vector2(p.x - corner.x, p.z - corner.z).magnitude < 0.6f;
                            }), Is.True, $"seed {seed}: {block.name}'s outer corner at {corner} has a corner-walls block.");
                        }
                }
            }
            Assert.That(anyLoop, Is.True, "City streets form loops, not only a tree.");
        }
        finally
        {
            EditorSceneManager.CloseScene(scene, true);
        }
    }
}
