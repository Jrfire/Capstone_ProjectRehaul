using System;
using System.Threading.Tasks;
using Unity.Services.Authentication;
using Unity.Services.Core;
using UnityEngine;

/// <summary>
/// Initializes Unity Gaming Services and signs in anonymously (needed for Unity Relay) while the main menu shows, so
/// hosting/joining starts without waiting. Persistent. <see cref="RelaySession"/> also calls
/// <see cref="EnsureReadyAsync"/> itself, so Base opened directly in the Editor works without the menu.
/// Each run signs in with its own random authentication profile, so two builds on one PC get different player IDs.
/// </summary>
[DefaultExecutionOrder(-2000)]
[DisallowMultipleComponent]
public sealed class ServicesBootstrap : MonoBehaviour
{
    private static ServicesBootstrap instance;
    private static Task<bool> initialization;
    private static string profile;

    /// <summary>True once Unity Services are initialized and the player is signed in.</summary>
    public static bool Ready =>
        UnityServices.State == ServicesInitializationState.Initialized && AuthenticationService.Instance.IsSignedIn;
    /// <summary>Why the last initialization failed (null when it has not failed).</summary>
    public static string FailureMessage { get; private set; }
    /// <summary>True while initialization/sign-in is running.</summary>
    public static bool Initializing => initialization != null && !initialization.IsCompleted;
    /// <summary>Tests set this so loading the menu scene never contacts Unity Services.</summary>
    public static bool SkipInitialization { get; set; }

    private void Awake()
    {
        if (instance != null && instance != this)
        {
            Destroy(gameObject);
            return;
        }
        instance = this;
        DontDestroyOnLoad(gameObject);
        if (!SkipInitialization)
            _ = EnsureReadyAsync();
    }

    /// <summary>Initializes Unity Services and signs in (once; retried after a failure). True when ready.</summary>
    public static Task<bool> EnsureReadyAsync()
    {
        if (Ready)
            return Task.FromResult(true);
        if (initialization == null || (initialization.IsCompleted && !initialization.Result))
            initialization = InitializeAsync();
        return initialization;
    }

    private static async Task<bool> InitializeAsync()
    {
        FailureMessage = null;
        try
        {
            if (UnityServices.State != ServicesInitializationState.Initialized)
            {
                profile ??= RandomProfile();
                var options = new InitializationOptions();
                options.SetProfile(profile);
                await UnityServices.InitializeAsync(options);
            }
            if (!AuthenticationService.Instance.IsSignedIn)
                await AuthenticationService.Instance.SignInAnonymouslyAsync();
            return true;
        }
        catch (Exception exception)
        {
            FailureMessage = "Could not reach Unity Services. Check your internet connection. (" + exception.Message + ")";
            Debug.LogWarning(FailureMessage);
            return false;
        }
    }

    private static string RandomProfile()
    {
        // Profiles allow at most 30 letters, digits, '-' and '_'.
        return "p" + Guid.NewGuid().ToString("N").Substring(0, 20);
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        instance = null;
        initialization = null;
        FailureMessage = null;
    }

    private void OnDestroy()
    {
        if (instance == this)
            instance = null;
    }
}
