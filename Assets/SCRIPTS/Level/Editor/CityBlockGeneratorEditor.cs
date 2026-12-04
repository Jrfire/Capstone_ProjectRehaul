using System.IO;
using UnityEditor;
using UnityEngine;

[CustomEditor(typeof(CityBlockGenerator))]
public sealed class CityBlockGeneratorEditor : Editor
{
    private const string PathFolder = "Assets/Prefab/_Prefab Path/";
    private const string BuildingFolder = "Assets/Prefab/_Prefab Buildings/";

    public override void OnInspectorGUI()
    {
        DrawDefaultInspector();
        var generator = (CityBlockGenerator)target;
        StreetBlock block = generator.GetComponent<StreetBlock>();

        EditorGUILayout.Space();
        EditorGUILayout.HelpBox(
            generator.IsFiller
                ? "City filler (no entrances): packed with buildings facing outward. Add it to a City MapManager's Filler Blocks."
                : "City block: 4-tile road from the centre to each centred entrance. 1 entrance = End Cap Blocks, 2+ = Connector " +
                  "Blocks of a City MapManager (the spawn block is a 1-entrance block in Spawn Blocks). All city blocks must share one size.",
            MessageType.Info);
        if (block != null && block.Size.x > 0f)
        {
            EditorGUILayout.HelpBox(
                $"Generated: {block.Size.x:0.##} x {block.Size.y:0.##} m, {block.Entrances.Count} entrance(s).", MessageType.Info);
        }

        using (new EditorGUI.DisabledScope(targets.Length != 1))
        {
            if (GUILayout.Button("Generate"))
                CityBlockBuilder.Generate(generator);
            if (GUILayout.Button("New Seed && Generate"))
            {
                Undo.RecordObject(generator, "New City Block Seed");
                generator.seed = Random.Range(int.MinValue, int.MaxValue);
                CityBlockBuilder.Generate(generator);
            }
            if (GUILayout.Button("Clear Generated"))
                CityBlockBuilder.Clear(generator);
            if (GUILayout.Button("Save As Prefab"))
                SaveAsPrefab(generator, true);
        }
    }

    /// <summary>Saves the block (with its generator, so it can be reopened and regenerated) to the output folder.</summary>
    public static GameObject SaveAsPrefab(CityBlockGenerator generator, bool interactive)
    {
        StreetBlock block = generator.GetComponent<StreetBlock>();
        if (block.Size.x <= 0f || generator.transform.Find(CityBlockBuilder.GeneratedName) == null)
        {
            Debug.LogError("Generate the city block before saving it as a prefab.", generator);
            return null;
        }
        if (PrefabUtility.IsPartOfPrefabInstance(generator.gameObject))
        {
            Debug.LogError("This object is already a prefab instance; open its prefab to edit it instead.", generator);
            return null;
        }

        string folder = generator.prefabFolder.TrimEnd('/');
        string name = string.IsNullOrWhiteSpace(generator.prefabName) ? generator.name : generator.prefabName.Trim();
        if (!folder.StartsWith("Assets") || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            Debug.LogError("Prefab Folder must be inside Assets and Prefab Name must be a valid file name.", generator);
            return null;
        }
        EnsureFolder(folder);
        string path = $"{folder}/{name}.prefab";
        if (interactive && AssetDatabase.LoadAssetAtPath<GameObject>(path) != null &&
            !EditorUtility.DisplayDialog("Overwrite city block?", $"{path} already exists. Overwrite it?", "Overwrite", "Cancel"))
            return null;

        GameObject prefab = PrefabUtility.SaveAsPrefabAsset(generator.gameObject, path, out bool success);
        if (!success)
        {
            Debug.LogError($"Could not save {path}.", generator);
            return null;
        }
        Debug.Log($"Saved city block to {path}.", prefab);
        return prefab;
    }

    public static void EnsureFolder(string folder)
    {
        if (AssetDatabase.IsValidFolder(folder))
            return;
        string parent = Path.GetDirectoryName(folder).Replace('\\', '/');
        EnsureFolder(parent);
        AssetDatabase.CreateFolder(parent, Path.GetFileName(folder));
    }

    /// <summary>Fills a new generator with the project's city tiles and buildings.</summary>
    public static void AssignDefaults(CityBlockGenerator generator)
    {
        generator.roadInsideTile = AssetDatabase.LoadAssetAtPath<GameObject>(PathFolder + "Road Inside.prefab");
        generator.roadOutsideTile = AssetDatabase.LoadAssetAtPath<GameObject>(PathFolder + "Road Outside.prefab");
        generator.pavementTile = AssetDatabase.LoadAssetAtPath<GameObject>(PathFolder + "Building Floor.prefab");
        var buildings = new System.Collections.Generic.List<GameObject>();
        for (int i = 1; i <= 9; i++)
        {
            var building = AssetDatabase.LoadAssetAtPath<GameObject>($"{BuildingFolder}Building {i}.prefab");
            if (building != null)
                buildings.Add(building);
        }
        generator.buildingPrefabs = buildings.ToArray();
        var lights = new System.Collections.Generic.List<GameObject>();
        foreach (string name in new[] { "Street Light 1", "Street Light 2" })
        {
            var light = AssetDatabase.LoadAssetAtPath<GameObject>($"{LitLampFolder}{name} (Lit).prefab")
                        ?? AssetDatabase.LoadAssetAtPath<GameObject>($"Assets/Prefab/_Prefab Obstacles/{name}.prefab");
            if (light != null)
                lights.Add(light);
        }
        generator.streetLightPrefabs = lights.ToArray();
    }

    /// <summary>Lit street lamp variants (spot light, glowing bulb and BrokenLightFlicker).</summary>
    public const string LitLampFolder = "Assets/PREFABS/City/";

    [MenuItem("Assets/Capstone/Regenerate Selected City Block Prefabs", true)]
    private static bool CanRegenerateSelectedPrefabs() => SelectedBlockPrefabPaths().Length > 0;

    /// <summary>Rebuilds saved city block prefabs with their stored settings and seed. Manual edits under Generated are replaced.</summary>
    [MenuItem("Assets/Capstone/Regenerate Selected City Block Prefabs", false, 21)]
    private static void RegenerateSelectedPrefabs()
    {
        string[] paths = SelectedBlockPrefabPaths();
        if (!EditorUtility.DisplayDialog("Regenerate city blocks",
                $"Regenerate {paths.Length} city block prefab(s) with their saved settings and seed? Manual changes under 'Generated' are replaced.",
                "Regenerate", "Cancel"))
            return;
        int succeeded = 0;
        foreach (string path in paths)
        {
            GameObject contents = PrefabUtility.LoadPrefabContents(path);
            try
            {
                if (CityBlockBuilder.Generate(contents.GetComponent<CityBlockGenerator>()))
                {
                    PrefabUtility.SaveAsPrefabAsset(contents, path);
                    succeeded++;
                }
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(contents);
            }
        }
        Debug.Log($"Regenerated {succeeded} of {paths.Length} city block prefab(s).");
    }

    private static string[] SelectedBlockPrefabPaths()
    {
        var paths = new System.Collections.Generic.List<string>();
        foreach (GameObject asset in Selection.GetFiltered<GameObject>(SelectionMode.Assets))
        {
            string path = AssetDatabase.GetAssetPath(asset);
            if (asset.GetComponent<CityBlockGenerator>() != null && path.EndsWith(".prefab"))
                paths.Add(path);
        }
        return paths.ToArray();
    }

    [MenuItem("GameObject/Capstone/City Block Generator", false, 11)]
    private static void CreateGenerator(MenuCommand command)
    {
        var gameObject = new GameObject("City Block");
        GameObjectUtility.SetParentAndAlign(gameObject, command.context as GameObject);
        gameObject.AddComponent<StreetBlock>();
        var generator = gameObject.AddComponent<CityBlockGenerator>();
        AssignDefaults(generator);
        generator.seed = Random.Range(int.MinValue, int.MaxValue);
        Undo.RegisterCreatedObjectUndo(gameObject, "Create City Block Generator");
        Selection.activeObject = gameObject;
    }
}
