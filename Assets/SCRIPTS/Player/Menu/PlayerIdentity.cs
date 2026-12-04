using System;
using UnityEngine;

/// <summary>
/// The local player's persistent id: the active <see cref="PlayerProfiles"/> profile's id, else this install's random
/// GUID in PlayerPrefs. Guests send it when connecting so the host's save keeps their player data (character, health,
/// items) between sessions, separately per profile; see <see cref="GameSaveManager.KeyFor"/>.
/// </summary>
public static class PlayerIdentity
{
    public const string PrefsKey = "Capstone.InstallId";
    public const int MaxLength = 64;

    public static string InstallId
    {
        get
        {
            ProfileData profile = PlayerProfiles.Active;
            if (profile != null && IsValid(profile.id))
                return profile.id;
            string id = PlayerPrefs.GetString(PrefsKey, string.Empty);
            if (!IsValid(id))
            {
                id = Guid.NewGuid().ToString("N");
                PlayerPrefs.SetString(PrefsKey, id);
                PlayerPrefs.Save();
            }
            return id;
        }
    }

    public static bool IsValid(string id)
    {
        if (string.IsNullOrEmpty(id) || id.Length > MaxLength)
            return false;
        foreach (char c in id)
        {
            if (!char.IsLetterOrDigit(c) && c != '-' && c != '_')
                return false;
        }
        return true;
    }
}