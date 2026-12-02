using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;

/// <summary>One local profile: its name is the player's username online; its id keys its save folder and identity.</summary>
[Serializable]
public sealed class ProfileData
{
    public string id;
    public string name;
    public string createdAt;
}

[Serializable]
internal sealed class ProfileIndex
{
    public string activeId;
    public List<ProfileData> profiles = new List<ProfileData>();
}

/// <summary>
/// Local player profiles (main menu, bottom right), stored in <c>persistentDataPath/Profiles/profiles.json</c>
/// (<see cref="RootOverride"/> redirects them, e.g. for tests). Each profile has its own
/// <see cref="SaveSystem.SlotCount"/> save slots under <c>Profiles/{id}/Saves</c>; the active profile's name is
/// <see cref="PlayerName.LocalName"/> and its id is <see cref="PlayerIdentity.InstallId"/>.
/// </summary>
public static class PlayerProfiles
{
    public const int MaxProfiles = 5;
    public const string IndexFileName = "profiles.json";

    /// <summary>When set, profiles live here instead of <c>persistentDataPath/Profiles</c> (no legacy save migration).</summary>
    public static string RootOverride
    {
        get => rootOverride;
        set
        {
            rootOverride = value;
            index = null;
        }
    }

    /// <summary>Raised after a profile is created, renamed, deleted or selected.</summary>
    public static event Action Changed;

    private static string rootOverride;
    private static ProfileIndex index;

    public static string Root =>
        string.IsNullOrEmpty(rootOverride) ? Path.Combine(Application.persistentDataPath, "Profiles") : rootOverride;

    private static string IndexPath => Path.Combine(Root, IndexFileName);

    /// <summary>Where saves lived before profiles existed; moved into the first profile created.</summary>
    public static string LegacySavesDirectory => Path.Combine(Application.persistentDataPath, "Saves");

    public static IReadOnlyList<ProfileData> Profiles => Index.profiles;
    public static int Count => Index.profiles.Count;
    public static bool HasProfile => Active != null;
    public static bool CanCreate => Count < MaxProfiles;

    public static ProfileData Active => Find(Index.activeId);
    public static string ActiveName => Active?.name;

    public static string SavesDirectory(string id) => Path.Combine(Root, id, "Saves");

    public static ProfileData Find(string id)
    {
        if (string.IsNullOrEmpty(id))
            return null;
        foreach (ProfileData profile in Index.profiles)
        {
            if (profile != null && profile.id == id)
                return profile;
        }
        return null;
    }

    /// <summary>Null when <paramref name="name"/> can be used (non-empty, unique ignoring case); otherwise why not.</summary>
    public static string ValidateName(string name, string ignoreId = null)
    {
        string clean = PlayerName.Sanitize(name);
        if (string.IsNullOrEmpty(clean))
            return "Enter a profile name.";
        foreach (ProfileData profile in Index.profiles)
        {
            if (profile.id != ignoreId && string.Equals(profile.name, clean, StringComparison.OrdinalIgnoreCase))
                return "A profile with that name already exists.";
        }
        return null;
    }

    /// <summary>Creates a profile and makes it active; null when the name is invalid or the limit is reached.</summary>
    public static ProfileData Create(string name)
    {
        if (!CanCreate || ValidateName(name) != null)
            return null;
        bool first = Count == 0;
        var profile = new ProfileData
        {
            id = Guid.NewGuid().ToString("N"),
            name = PlayerName.Sanitize(name),
            createdAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
        };
        Index.profiles.Add(profile);
        Index.activeId = profile.id;
        if (first && string.IsNullOrEmpty(rootOverride))
            MigrateLegacySaves(profile.id);
        Save();
        return profile;
    }

    public static bool Rename(string id, string name)
    {
        ProfileData profile = Find(id);
        if (profile == null || ValidateName(name, id) != null)
            return false;
        profile.name = PlayerName.Sanitize(name);
        Save();
        return true;
    }

    public static bool Select(string id)
    {
        if (Find(id) == null)
            return false;
        Index.activeId = id;
        Save();
        return true;
    }

    /// <summary>Deletes a profile and its saves; the first remaining profile (or none) becomes active.</summary>
    public static bool Delete(string id)
    {
        ProfileData profile = Find(id);
        if (profile == null)
            return false;
        Index.profiles.Remove(profile);
        if (Index.activeId == id)
            Index.activeId = Index.profiles.Count > 0 ? Index.profiles[0].id : null;
        try
        {
            string folder = Path.Combine(Root, id);
            if (Directory.Exists(folder))
                Directory.Delete(folder, true);
        }
        catch (Exception exception)
        {
            Debug.LogError($"Could not delete profile folder for \"{profile.name}\": {exception.Message}");
        }
        Save();
        return true;
    }

    /// <summary>Forgets the cached index so the next access reads the file again.</summary>
    public static void Reload() => index = null;

    private static ProfileIndex Index
    {
        get
        {
            if (index == null)
                index = Load();
            return index;
        }
    }

    private static ProfileIndex Load()
    {
        try
        {
            if (File.Exists(IndexPath))
            {
                ProfileIndex loaded = JsonUtility.FromJson<ProfileIndex>(File.ReadAllText(IndexPath));
                if (loaded != null)
                {
                    loaded.profiles ??= new List<ProfileData>();
                    loaded.profiles.RemoveAll(profile => profile == null || !PlayerIdentity.IsValid(profile.id));
                    if (loaded.profiles.Count > 0 && loaded.profiles.Find(profile => profile.id == loaded.activeId) == null)
                        loaded.activeId = loaded.profiles[0].id;
                    return loaded;
                }
            }
        }
        catch (Exception exception)
        {
            Debug.LogError($"Could not read profiles: {exception.Message}");
        }
        return new ProfileIndex();
    }

    private static void Save()
    {
        try
        {
            Directory.CreateDirectory(Root);
            string temporary = IndexPath + ".tmp";
            File.WriteAllText(temporary, JsonUtility.ToJson(Index, true));
            if (File.Exists(IndexPath))
                File.Delete(IndexPath);
            File.Move(temporary, IndexPath);
        }
        catch (Exception exception)
        {
            Debug.LogError($"Could not write profiles: {exception.Message}");
        }
        Changed?.Invoke();
    }

    private static void MigrateLegacySaves(string id)
    {
        try
        {
            string legacy = LegacySavesDirectory;
            if (!Directory.Exists(legacy))
                return;
            string target = SavesDirectory(id);
            Directory.CreateDirectory(target);
            foreach (string file in Directory.GetFiles(legacy, "save*.json"))
                File.Move(file, Path.Combine(target, Path.GetFileName(file)));
        }
        catch (Exception exception)
        {
            Debug.LogError($"Could not move old saves into the new profile: {exception.Message}");
        }
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        index = null;
        Changed = null;
    }
}
