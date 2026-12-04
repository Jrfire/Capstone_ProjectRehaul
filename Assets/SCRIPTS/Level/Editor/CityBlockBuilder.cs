using System;
using System.Collections.Generic;
using Capstone.Audio;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;
using Random = System.Random;

/// <summary>
/// Builds a city block from a <see cref="CityBlockGenerator"/> in block space (origin = block centre, Y = road surface).
/// The road is 4 tiles wide (Outside, Inside, Inside turned 180, Outside) from the centre to each centred entrance; the
/// centre is a 4x4 square of Road Outside unless the road runs straight through. Everything else is pavement with
/// buildings facing the road.
/// </summary>
public static class CityBlockBuilder
{
    public const string GeneratedName = StreetBlockBuilder.GeneratedName;
    private const float Epsilon = 0.001f;
    private const int FillAttempts = 120;
    private const int DecorationAttempts = 40;

    public static bool Generate(CityBlockGenerator generator)
    {
        try
        {
            Build(generator);
            return true;
        }
        catch (StreetBlockGenerationException exception)
        {
            Debug.LogError($"City block '{generator.name}' was not generated: {exception.Message}", generator);
            return false;
        }
    }

    public static void Clear(CityBlockGenerator generator)
    {
        Transform existing = generator.transform.Find(GeneratedName);
        if (existing != null)
            Undo.DestroyObjectImmediate(existing.gameObject);
        StreetBlock block = generator.GetComponent<StreetBlock>();
        Undo.RecordObject(block, "Clear City Block");
        block.ApplyLayout(Vector2Int.zero, Vector2.zero, 1, generator.seed, Array.Empty<StreetBlockEntrance>());
    }

    /// <summary>Builds the block, replacing previous content only on success. Throws on invalid settings.</summary>
    public static void Build(CityBlockGenerator generator)
    {
        if (PrefabUtility.IsPartOfPrefabInstance(generator.gameObject))
            throw new StreetBlockGenerationException(
                "this object is a prefab instance. Open the prefab (double-click it) to regenerate it, or unpack the instance first.");

        var context = new Context(generator);
        GameObject root = new GameObject(GeneratedName + " (building)");
        root.transform.SetParent(generator.transform, false);
        try
        {
            context.Run(root.transform);
        }
        catch
        {
            Object.DestroyImmediate(root);
            throw;
        }

        Transform previous = generator.transform.Find(GeneratedName);
        if (previous != null)
            Undo.DestroyObjectImmediate(previous.gameObject);
        root.name = GeneratedName;
        root.transform.SetSiblingIndex(0);
        Undo.RegisterCreatedObjectUndo(root, "Generate City Block");
        StreetBlock block = generator.GetComponent<StreetBlock>();
        Undo.RecordObject(block, "Generate City Block");
        int n = generator.sizeInTiles;
        block.ApplyLayout(new Vector2Int(n, n), context.TileSize, n, generator.seed, context.Entrances);
        EditorUtility.SetDirty(block);
    }

    /// <summary>
    /// Road tile and yaw for tile (<paramref name="x"/>, <paramref name="z"/>) of an <paramref name="n"/>-tile block, or false
    /// for pavement. Road Inside's lane line is on its -X edge at yaw 0, so the two inner lanes face each other.
    /// </summary>
    public static bool TryGetRoadTile(int n, BlockSides sides, int x, int z, out bool inside, out float yaw)
    {
        inside = false;
        yaw = 0f;
        int lo = n / 2 - CityBlockGenerator.RoadWidthTiles / 2;
        int hi = lo + CityBlockGenerator.RoadWidthTiles;
        bool inX = x >= lo && x < hi;
        bool inZ = z >= lo && z < hi;
        bool has(BlockSide side) => (sides & side.ToFlag()) != 0;

        bool northSouth;
        if (inX && inZ)
        {
            bool straightZ = sides == (BlockSides.North | BlockSides.South);
            bool straightX = sides == (BlockSides.West | BlockSides.East);
            if (!straightZ && !straightX)
                return true; // Road Outside centre square where the road turns, splits or ends.
            northSouth = straightZ;
        }
        else if (inZ && ((x < lo && has(BlockSide.West)) || (x >= hi && has(BlockSide.East))))
            northSouth = false;
        else if (inX && ((z < lo && has(BlockSide.South)) || (z >= hi && has(BlockSide.North))))
            northSouth = true;
        else
            return false;

        int lane = northSouth ? x - lo : z - lo;
        if (lane == 0 || lane == 3)
            return true;
        inside = true;
        // North-south road: lanes across X, line on +X (yaw 180) then -X (yaw 0). East-west: line on +Z (yaw 90) then -Z (yaw 270).
        yaw = northSouth ? (lane == 1 ? 180f : 0f) : (lane == 1 ? 90f : 270f);
        return true;
    }

    private sealed class FrontageLine
    {
        public BlockSide Normal; // direction from the road into the pavement
        public float Edge;       // road edge coordinate along Normal's axis
        public float Start;
        public float End;
    }

    private sealed class Context
    {
        private readonly CityBlockGenerator settings;
        private readonly Random random;
        private readonly Dictionary<(GameObject, float), Bounds> tileBounds = new Dictionary<(GameObject, float), Bounds>();
        private readonly Dictionary<GameObject, Vector3> prefabSizes = new Dictionary<GameObject, Vector3>();
        private readonly List<Rect> roads = new List<Rect>();
        private readonly List<Rect> occupied = new List<Rect>();
        private readonly List<FrontageLine> lines = new List<FrontageLine>();
        private Transform blockSpace;
        private float half;
        private float tile;
        private float pavementTop;
        private bool[,] isRoad;

        public Context(CityBlockGenerator settings)
        {
            this.settings = settings;
            random = new Random(settings.seed);
        }

        public Vector2 TileSize => new Vector2(tile, tile);
        public List<StreetBlockEntrance> Entrances { get; } = new List<StreetBlockEntrance>();

        public void Run(Transform root)
        {
            blockSpace = root.parent;
            Validate();
            int n = settings.sizeInTiles;
            Vector3 tileSize = SizeOf(settings.roadOutsideTile);
            tile = tileSize.x;
            if (Mathf.Abs(tileSize.x - tileSize.z) > 0.01f || tile <= 0f)
                throw new StreetBlockGenerationException($"Road Outside must be a square tile (measured {tileSize.x:0.##} x {tileSize.z:0.##} m).");
            CheckTile(settings.roadInsideTile, "Road Inside");
            CheckTile(settings.pavementTile, "Pavement");
            pavementTop = SizeOf(settings.pavementTile).y;
            half = n * tile * 0.5f;

            BlockSides sides = settings.entranceSides & BlockSides.All;
            Transform floor = Group(root, "Floor");
            floor.gameObject.AddComponent<GroundSurface>().Type = GroundSurfaceType.Solid;
            BuildFloor(floor, n, sides);
            foreach (BlockSide side in BlockSideUtility.All)
            {
                if ((sides & side.ToFlag()) != 0)
                    Entrances.Add(new StreetBlockEntrance(side, 0, CityBlockGenerator.RoadWidthTiles * tile, side.Outward() * half, null));
            }

            Transform buildings = Group(root, "Buildings");
            Transform decorations = Group(root, "Decorations");
            FindFrontageLines(n, sides);
            PlaceFrontBuildings(buildings);
            FillBuildings(buildings);
            PlaceStreetLights(decorations);
            PlaceDecorations(decorations);
        }

        private void Validate()
        {
            int n = settings.sizeInTiles;
            if (n < 8 || n % 2 != 0)
                throw new StreetBlockGenerationException("Size In Tiles must be even and at least 8.");
            if (settings.roadInsideTile == null || settings.roadOutsideTile == null || settings.pavementTile == null)
                throw new StreetBlockGenerationException("assign the Road Inside, Road Outside and Pavement tiles.");
        }

        private void CheckTile(GameObject prefab, string label)
        {
            Vector3 size = SizeOf(prefab);
            if (Mathf.Abs(size.x - tile) > 0.05f || Mathf.Abs(size.z - tile) > 0.05f)
                throw new StreetBlockGenerationException($"{label} is {size.x:0.##} x {size.z:0.##} m but Road Outside is {tile:0.##} m; all city tiles must match.");
        }

        private Vector3 TileCentre(int x, int z) => new Vector3(-half + (x + 0.5f) * tile, 0f, -half + (z + 0.5f) * tile);

        private void BuildFloor(Transform floor, int n, BlockSides sides)
        {
            isRoad = new bool[n, n];
            Transform tiles = Group(floor, "Tiles");
            for (int x = 0; x < n; x++)
            {
                for (int z = 0; z < n; z++)
                {
                    bool road = TryGetRoadTile(n, sides, x, z, out bool inside, out float yaw);
                    isRoad[x, z] = road;
                    GameObject prefab = road ? (inside ? settings.roadInsideTile : settings.roadOutsideTile) : settings.pavementTile;
                    PlaceTile(prefab, tiles, yaw, TileCentre(x, z), road);
                }
            }

            int lo = n / 2 - CityBlockGenerator.RoadWidthTiles / 2;
            int hi = lo + CityBlockGenerator.RoadWidthTiles;
            AddRoad(lo, lo, hi, hi);
            if ((sides & BlockSides.West) != 0) AddRoad(0, lo, lo, hi);
            if ((sides & BlockSides.East) != 0) AddRoad(hi, lo, n, hi);
            if ((sides & BlockSides.South) != 0) AddRoad(lo, 0, hi, lo);
            if ((sides & BlockSides.North) != 0) AddRoad(lo, hi, hi, n);

            if (!settings.addFloorColliders)
                return;
            Transform colliders = Group(floor, "Colliders");
            foreach (Rect road in roads)
                AddFloorBox(colliders, "Road", road, 0f);
            // Pavement: merge each row's runs, then stack identical runs of neighbouring rows.
            var open = new Dictionary<(int, int), (int z0, int z1)>();
            void Flush((int x0, int x1) run, (int z0, int z1) span) =>
                AddFloorBox(colliders, "Pavement", Rect.MinMaxRect(-half + run.x0 * tile, -half + span.z0 * tile, -half + run.x1 * tile, -half + span.z1 * tile), pavementTop);
            for (int z = 0; z <= n; z++)
            {
                var runs = new HashSet<(int, int)>();
                for (int x = 0; z < n && x < n;)
                {
                    if (isRoad[x, z]) { x++; continue; }
                    int start = x;
                    while (x < n && !isRoad[x, z])
                        x++;
                    runs.Add((start, x));
                }
                foreach (var entry in new List<KeyValuePair<(int, int), (int, int)>>(open))
                {
                    if (runs.Contains(entry.Key))
                        continue;
                    Flush(entry.Key, entry.Value);
                    open.Remove(entry.Key);
                }
                foreach ((int, int) run in runs)
                    open[run] = open.TryGetValue(run, out (int z0, int z1) span) ? (span.z0, z + 1) : (z, z + 1);
            }
        }

        private void AddRoad(int x0, int z0, int x1, int z1) =>
            roads.Add(Rect.MinMaxRect(-half + x0 * tile, -half + z0 * tile, -half + x1 * tile, -half + z1 * tile));

        private static void AddFloorBox(Transform parent, string name, Rect rect, float top)
        {
            const float depth = 0.5f;
            var box = new GameObject(name).AddComponent<BoxCollider>();
            box.transform.SetParent(parent, false);
            box.transform.localPosition = new Vector3(rect.center.x, top - depth * 0.5f, rect.center.y);
            box.size = new Vector3(rect.width, depth, rect.height);
        }

        private void PlaceTile(GameObject prefab, Transform parent, float yaw, Vector3 centre, bool road)
        {
            if (!tileBounds.TryGetValue((prefab, yaw), out Bounds bounds))
            {
                GameObject probe = Spawn(prefab, blockSpace, yaw);
                bounds = StreetBlockBuilder.MeasureIn(probe, blockSpace);
                Object.DestroyImmediate(probe);
                tileBounds[(prefab, yaw)] = bounds;
            }
            GameObject instance = Spawn(prefab, parent, yaw);
            // Road surface at Y = 0; pavement stands on Y = 0 so its top is a curb.
            float y = road ? -bounds.max.y : -bounds.min.y;
            instance.transform.localPosition = new Vector3(centre.x - bounds.center.x, y, centre.z - bounds.center.z);
        }

        /// <summary>Every straight run of road edge that borders pavement, with the direction into that pavement.</summary>
        private void FindFrontageLines(int n, BlockSides sides)
        {
            if ((sides & BlockSides.All) == BlockSides.None)
            {
                // Filler: buildings line the block edges facing outward, toward the neighbouring streets.
                foreach (BlockSide side in BlockSideUtility.All)
                {
                    lines.Add(new FrontageLine
                    {
                        Normal = side.Opposite(),
                        Edge = -half + settings.edgeMargin - settings.sidewalkWidth,
                        Start = -half,
                        End = half
                    });
                }
                return;
            }

            foreach (BlockSide normal in BlockSideUtility.All)
            {
                Vector2Int step = CityLayoutPlanner.Step(normal);
                bool alongX = normal == BlockSide.South || normal == BlockSide.North;
                for (int a = 0; a < n; a++)
                {
                    int runStart = -1;
                    for (int b = 0; b <= n; b++)
                    {
                        bool edge = false;
                        if (b < n)
                        {
                            int x = alongX ? b : a;
                            int z = alongX ? a : b;
                            int nx = x + step.x, nz = z + step.y;
                            edge = isRoad[x, z] && nx >= 0 && nz >= 0 && nx < n && nz < n && !isRoad[nx, nz];
                        }
                        if (edge && runStart < 0)
                            runStart = b;
                        else if (!edge && runStart >= 0)
                        {
                            float roadEdge = -half + (a + (step.x + step.y > 0 ? 1 : 0)) * tile;
                            lines.Add(new FrontageLine
                            {
                                Normal = normal,
                                Edge = (step.x + step.y > 0 ? 1f : -1f) * roadEdge,
                                Start = -half + runStart * tile,
                                End = -half + b * tile
                            });
                            runStart = -1;
                        }
                    }
                }
            }
        }

        /// <summary>Footprint of something placed against <paramref name="line"/>: along [start, start+width], depth [near, far] from the road edge.</summary>
        private static Rect LineRect(FrontageLine line, float along0, float along1, float near, float far)
        {
            bool alongX = line.Normal == BlockSide.South || line.Normal == BlockSide.North;
            float sign = line.Normal == BlockSide.East || line.Normal == BlockSide.North ? 1f : -1f;
            float d0 = sign * (line.Edge + near);
            float d1 = sign * (line.Edge + far);
            return alongX
                ? Rect.MinMaxRect(along0, Mathf.Min(d0, d1), along1, Mathf.Max(d0, d1))
                : Rect.MinMaxRect(Mathf.Min(d0, d1), along0, Mathf.Max(d0, d1), along1);
        }

        /// <summary>Yaw that turns a +Z front to face back toward the road from a line's pavement side.</summary>
        private static float FaceRoadYaw(FrontageLine line) => line.Normal.InwardYaw();

        private void PlaceFrontBuildings(Transform parent)
        {
            if (settings.buildingPrefabs == null || settings.buildingPrefabs.Length == 0)
                return;
            var order = new List<FrontageLine>(lines);
            order.Sort((a, b) => (b.End - b.Start).CompareTo(a.End - a.Start));
            foreach (FrontageLine line in order)
            {
                float yaw = FaceRoadYaw(line) + settings.buildingFrontYaw;
                float cursor = line.Start;
                while (cursor < line.End)
                {
                    bool placed = false;
                    foreach (GameObject prefab in Shuffled(settings.buildingPrefabs))
                    {
                        Vector2 footprint = Footprint(prefab, yaw - FaceRoadYaw(line));
                        Rect rect = LineRect(line, cursor, cursor + footprint.x, settings.sidewalkWidth, settings.sidewalkWidth + footprint.y);
                        if (!Fits(rect))
                            continue;
                        PlaceAt(prefab, parent, yaw, rect);
                        cursor = rect.width > 0f ? cursor + footprint.x + settings.buildingGap : cursor + 1f;
                        placed = true;
                        break;
                    }
                    if (!placed)
                        cursor += 1f;
                }
            }
        }

        /// <summary>Extra buildings anywhere they still fit (mostly fillers' centres), facing a random road-side direction.</summary>
        private void FillBuildings(Transform parent)
        {
            if (settings.buildingPrefabs == null || settings.buildingPrefabs.Length == 0)
                return;
            for (int attempt = 0; attempt < FillAttempts; attempt++)
            {
                GameObject prefab = settings.buildingPrefabs[random.Next(settings.buildingPrefabs.Length)];
                if (prefab == null)
                    continue;
                float yaw = 90f * random.Next(4);
                Vector2 footprint = Footprint(prefab, yaw);
                float x = (float)(random.NextDouble() * (2f * half - footprint.x)) - half;
                float z = (float)(random.NextDouble() * (2f * half - footprint.y)) - half;
                Rect rect = new Rect(Mathf.Round(x), Mathf.Round(z), footprint.x, footprint.y);
                if (Fits(rect))
                    PlaceAt(prefab, parent, yaw + settings.buildingFrontYaw, rect);
            }
        }

        private bool Fits(Rect rect)
        {
            float margin = settings.edgeMargin;
            if (rect.xMin < -half + margin - Epsilon || rect.xMax > half - margin + Epsilon ||
                rect.yMin < -half + margin - Epsilon || rect.yMax > half - margin + Epsilon)
                return false;
            Rect padded = Grow(rect, settings.buildingGap * 0.5f);
            foreach (Rect taken in occupied)
            {
                if (Overlaps(padded, Grow(taken, settings.buildingGap * 0.5f)))
                    return false;
            }
            Rect walk = Grow(rect, settings.sidewalkWidth);
            foreach (Rect road in roads)
            {
                if (Overlaps(walk, road))
                    return false;
            }
            return true;
        }

        private void PlaceStreetLights(Transform parent)
        {
            if (settings.streetLightPrefabs == null || settings.streetLightPrefabs.Length == 0 || IsFillerBlock)
                return;
            foreach (FrontageLine line in lines)
            {
                float length = line.End - line.Start;
                int count = Mathf.FloorToInt(length / settings.streetLightSpacing);
                if (count == 0)
                    continue;
                float spacing = length / count;
                for (int k = 0; k < count; k++)
                {
                    GameObject prefab = settings.streetLightPrefabs[random.Next(settings.streetLightPrefabs.Length)];
                    if (prefab == null)
                        continue;
                    float yaw = FaceRoadYaw(line);
                    Vector2 footprint = Footprint(prefab, 0f);
                    float along = line.Start + spacing * (k + 0.5f) - footprint.x * 0.5f;
                    Rect rect = LineRect(line, along, along + footprint.x, 0.3f, 0.3f + footprint.y);
                    if (!InsideBlock(rect) || Blocked(rect))
                        continue;
                    PlaceAt(prefab, parent, yaw, rect, pavementTop);
                }
            }
        }

        private void PlaceDecorations(Transform parent)
        {
            if (settings.decorationPrefabs == null || settings.decorationPrefabs.Length == 0 || lines.Count == 0)
                return;
            int placed = 0;
            for (int attempt = 0; attempt < DecorationAttempts && placed < settings.decorationCount; attempt++)
            {
                GameObject prefab = settings.decorationPrefabs[random.Next(settings.decorationPrefabs.Length)];
                if (prefab == null)
                    continue;
                FrontageLine line = lines[random.Next(lines.Count)];
                Vector2 footprint = Footprint(prefab, 0f);
                float near = 0.3f + (float)random.NextDouble() * Mathf.Max(0f, settings.sidewalkWidth - footprint.y - 0.6f);
                float along = Mathf.Lerp(line.Start, line.End - footprint.x, (float)random.NextDouble());
                Rect rect = LineRect(line, along, along + footprint.x, near, near + footprint.y);
                if (!InsideBlock(rect) || Blocked(Grow(rect, 0.5f)))
                    continue;
                PlaceAt(prefab, parent, FaceRoadYaw(line), rect, pavementTop);
                placed++;
            }
        }

        private bool IsFillerBlock => (settings.entranceSides & BlockSides.All) == BlockSides.None;

        private bool InsideBlock(Rect rect) =>
            rect.xMin >= -half - Epsilon && rect.xMax <= half + Epsilon && rect.yMin >= -half - Epsilon && rect.yMax <= half + Epsilon;

        private bool Blocked(Rect rect)
        {
            foreach (Rect taken in occupied)
            {
                if (Overlaps(rect, taken))
                    return true;
            }
            foreach (Rect road in roads)
            {
                if (Overlaps(rect, road))
                    return true;
            }
            return false;
        }

        private static Rect Grow(Rect rect, float amount) =>
            Rect.MinMaxRect(rect.xMin - amount, rect.yMin - amount, rect.xMax + amount, rect.yMax + amount);

        private static bool Overlaps(Rect a, Rect b) =>
            a.xMin < b.xMax - Epsilon && b.xMin < a.xMax - Epsilon && a.yMin < b.yMax - Epsilon && b.yMin < a.yMax - Epsilon;

        /// <summary>Footprint (along the line, depth from it) of a prefab turned by <paramref name="yaw"/> relative to the line.</summary>
        private Vector2 Footprint(GameObject prefab, float yaw)
        {
            Vector3 size = SizeOf(prefab);
            bool swapped = Mathf.RoundToInt(Mathf.Repeat(yaw, 180f) / 90f) % 2 == 1;
            return swapped ? new Vector2(size.z, size.x) : new Vector2(size.x, size.z);
        }

        private GameObject PlaceAt(GameObject prefab, Transform parent, float yaw, Rect rect, float? groundY = null)
        {
            GameObject instance = Spawn(prefab, parent, yaw);
            Bounds bounds = StreetBlockBuilder.MeasureIn(instance, blockSpace);
            float y = (groundY ?? pavementTop) - bounds.min.y;
            instance.transform.localPosition += new Vector3(rect.center.x - bounds.center.x, y, rect.center.y - bounds.center.z);
            occupied.Add(rect);
            if (settings.addMissingColliders && instance.GetComponentInChildren<Collider>(true) == null)
            {
                Bounds local = StreetBlockBuilder.MeasureIn(instance, instance.transform);
                BoxCollider collider = instance.AddComponent<BoxCollider>();
                collider.center = local.center;
                collider.size = local.size;
            }
            return instance;
        }

        private IEnumerable<GameObject> Shuffled(GameObject[] prefabs)
        {
            var list = new List<GameObject>();
            foreach (GameObject prefab in prefabs)
            {
                if (prefab != null)
                    list.Add(prefab);
            }
            for (int i = list.Count - 1; i > 0; i--)
            {
                int j = random.Next(i + 1);
                (list[i], list[j]) = (list[j], list[i]);
            }
            return list;
        }

        /// <summary>Unrotated size of a prefab (X = width, Z = depth with its front facing +Z).</summary>
        private Vector3 SizeOf(GameObject prefab)
        {
            if (prefabSizes.TryGetValue(prefab, out Vector3 size))
                return size;
            var temporary = new GameObject("City block measurement") { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                GameObject instance = Spawn(prefab, temporary.transform, 0f);
                size = StreetBlockBuilder.MeasureIn(instance, temporary.transform).size;
            }
            finally
            {
                Object.DestroyImmediate(temporary);
            }
            prefabSizes[prefab] = size;
            return size;
        }

        private static GameObject Spawn(GameObject prefab, Transform parent, float yaw)
        {
            GameObject instance = PrefabUtility.IsPartOfPrefabAsset(prefab)
                ? (GameObject)PrefabUtility.InstantiatePrefab(prefab, parent)
                : Object.Instantiate(prefab, parent);
            instance.SetActive(true);
            instance.transform.localPosition = Vector3.zero;
            instance.transform.localRotation = Quaternion.Euler(0f, yaw, 0f);
            return instance;
        }

        private static Transform Group(Transform root, string name)
        {
            var group = new GameObject(name);
            group.transform.SetParent(root, false);
            return group.transform;
        }
    }
}
