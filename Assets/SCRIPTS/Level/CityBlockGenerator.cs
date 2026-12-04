using UnityEngine;

/// <summary>
/// Authoring settings for a city block: a square of pavement with a 4-tile road from the block centre to each entrance
/// (entrances exactly centred on their side) and big buildings on the pavement facing the road. City blocks have no walls
/// (MapManager's City layout walls the map's outer edge) and no entrance obstacles. Use the Generate button in the
/// Inspector (Editor only); the generated content and the <see cref="StreetBlock"/> layout are what MapManager uses.
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(StreetBlock))]
public sealed class CityBlockGenerator : MonoBehaviour
{
    /// <summary>Road width in tiles: Road Outside, Road Inside, Road Inside (turned 180), Road Outside.</summary>
    public const int RoadWidthTiles = 4;

    [Header("Size")]
    [Tooltip("Tiles along each side of the square block (even, at least 8). Every city block on a map must use the same size.")]
    public int sizeInTiles = 20;

    [Header("Entrances")]
    [Tooltip("Sides with a road to the block edge. Entrances are 4 tiles wide and centred. None = filler block (pavement and buildings only).")]
    public BlockSides entranceSides = BlockSides.West | BlockSides.East;

    [Header("Floor")]
    [Tooltip("Road tile with the lane line along its -X edge (Road Inside). The two middle road lanes use it, one turned 180 degrees.")]
    public GameObject roadInsideTile;
    [Tooltip("Plain road tile (Road Outside): the outer road lanes and the 4x4 centre where the road turns or ends.")]
    public GameObject roadOutsideTile;
    [Tooltip("Pavement tile (Building Floor) laid everywhere that is not road.")]
    public GameObject pavementTile;
    [Tooltip("Add box colliders for the road and pavement (the tiles have none) so players and the NavMesh can walk on them.")]
    public bool addFloorColliders = true;

    [Header("Buildings")]
    [Tooltip("Buildings placed on the pavement, front facing the road.")]
    public GameObject[] buildingPrefabs;
    [Tooltip("Yaw added so a building's front faces the road (0 = the prefab's +Z side is its front).")]
    public float buildingFrontYaw;
    [Min(0f), Tooltip("Sidewalk kept free between the road and building fronts.")]
    public float sidewalkWidth = 2.5f;
    [Min(0f), Tooltip("Gap between neighbouring buildings along the road (an alley). 0 = touching.")]
    public float buildingGap = 1.5f;
    [Min(0f), Tooltip("Gap kept between buildings and the block edge, so neighbouring blocks' buildings do not touch.")]
    public float edgeMargin = 1f;
    [Tooltip("Add box colliders to placed objects that have none.")]
    public bool addMissingColliders = true;

    [Header("Street furniture")]
    [Tooltip("Street lights placed along the sidewalk facing the road (front = +Z toward the road).")]
    public GameObject[] streetLightPrefabs;
    [Min(2f), Tooltip("Distance between street lights along a road.")]
    public float streetLightSpacing = 15f;
    [Tooltip("Small props (barricades, plants...) scattered on the sidewalks.")]
    public GameObject[] decorationPrefabs;
    [Min(0)] public int decorationCount = 4;

    [Header("Generation")]
    public int seed;

    [Header("Output")]
    [Tooltip("Folder (inside Assets) that Save As Prefab writes to.")]
    public string prefabFolder = "Assets/PREFABS/CityBlocks";
    [Tooltip("Prefab file name; empty = this object's name.")]
    public string prefabName = "";

    public bool IsFiller => (entranceSides & BlockSides.All) == BlockSides.None;
}
