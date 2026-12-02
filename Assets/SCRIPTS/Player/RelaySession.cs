using System;
using System.Threading.Tasks;
using Mirror;
using Unity.Services.Relay;
using Unity.Services.Relay.Models;
using UnityEngine;

/// <summary>
/// Starts menu-launched sessions through Unity Relay: hosting creates a Relay allocation (<see cref="MaxGuests"/>
/// guests) and a short join code, joining uses a code. Both go through <see cref="RelayTransport"/>, so nobody needs
/// port forwarding. Failures return to the main menu with a notice. Base opened directly in the Editor keeps the
/// NetworkManagerHUD (direct UDP, localhost) and offers Relay host/join buttons in a small debug box.
/// </summary>
[DefaultExecutionOrder(-1000)]
[DisallowMultipleComponent]
[RequireComponent(typeof(SteamNetworkManager), typeof(NetworkManagerHUD), typeof(RelayTransport))]
public sealed class RelaySession : MonoBehaviour
{
    public const string HostFailedNotice = "Could not start the game online.";
    public const string JoinFailedNotice = "Could not join with that code. Check the code and that the host is still in the base.";
    public const int MinJoinCodeLength = 6;
    public const int MaxJoinCodeLength = 12;

    private static bool applicationQuitting;

    private NetworkManager manager;
    private RelayTransport transport;
    private string debugCode = string.Empty;

    public static RelaySession Instance { get; private set; }
    /// <summary>True while a Relay host/join is being set up.</summary>
    public bool Busy { get; private set; }
    /// <summary>The last Relay setup problem (shown in the Editor debug box).</summary>
    public string LastError { get; private set; }
    /// <summary>Code friends type into Join (host and guests alike); null without a Relay session.</summary>
    public string JoinCode => transport != null ? transport.JoinCode : null;
    /// <summary>Guests a hosted Relay allocation accepts (NetworkManager max connections minus the host).</summary>
    public int MaxGuests => Mathf.Clamp(manager != null ? manager.maxConnections - 1 : 5, 1, 99);

    private void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Debug.LogWarning("Ignoring a duplicate RelaySession.", this);
            enabled = false;
            return;
        }
        Instance = this;
        manager = GetComponent<NetworkManager>();
        transport = GetComponent<RelayTransport>();
    }

    private void Start()
    {
        if (Instance != this)
            return;
        // The NetworkManagerHUD is only a debug panel for Base opened directly in the Editor.
        if (MenuLaunch.FromMenu)
            GetComponent<NetworkManagerHUD>().enabled = false;

        switch (MenuLaunch.Consume(out int _, out string code))
        {
            case MenuLaunch.Mode.Host:
                HostWithRelay();
                break;
            case MenuLaunch.Mode.Join:
                JoinWithRelay(code);
                break;
        }
    }

    /// <summary>Normalizes a typed join code (trimmed, upper case); false when it cannot be a Relay code.</summary>
    public static bool TryNormalizeJoinCode(string input, out string code)
    {
        code = null;
        if (string.IsNullOrWhiteSpace(input))
            return false;
        string trimmed = input.Trim().ToUpperInvariant();
        if (trimmed.Length < MinJoinCodeLength || trimmed.Length > MaxJoinCodeLength)
            return false;
        foreach (char c in trimmed)
        {
            if (!(c >= 'A' && c <= 'Z') && !(c >= '0' && c <= '9'))
                return false;
        }
        code = trimmed;
        return true;
    }

    public async void HostWithRelay()
    {
        if (!CanStart())
            return;
        Busy = true;
        LastError = null;
        try
        {
            if (!await ServicesBootstrap.EnsureReadyAsync())
                throw new InvalidOperationException(ServicesBootstrap.FailureMessage);
            Allocation allocation = await RelayService.Instance.CreateAllocationAsync(MaxGuests);
            string code = await RelayService.Instance.GetJoinCodeAsync(allocation.AllocationId);
            if (!StillWanted())
                return;
            transport.UseRelay(AllocationUtils.ToRelayServerData(allocation, "dtls"), code);
            manager.StartHost();
            if (!NetworkServer.active)
                throw new InvalidOperationException("The Relay server did not start.");
            Debug.Log($"Hosting through Unity Relay. Join code: {code}", this);
        }
        catch (Exception exception)
        {
            Fail(HostFailedNotice, exception);
        }
        finally
        {
            Busy = false;
        }
    }

    public async void JoinWithRelay(string input)
    {
        if (!CanStart())
            return;
        if (!TryNormalizeJoinCode(input, out string code))
        {
            Fail(JoinFailedNotice, new ArgumentException($"'{input}' is not a valid join code."));
            return;
        }
        Busy = true;
        LastError = null;
        try
        {
            if (!await ServicesBootstrap.EnsureReadyAsync())
                throw new InvalidOperationException(ServicesBootstrap.FailureMessage);
            JoinAllocation allocation = await RelayService.Instance.JoinAllocationAsync(code);
            if (!StillWanted())
                return;
            transport.UseRelay(AllocationUtils.ToRelayServerData(allocation, "dtls"), code);
            manager.StartClient();
        }
        catch (Exception exception)
        {
            Fail(JoinFailedNotice, exception);
        }
        finally
        {
            Busy = false;
        }
    }

    private bool CanStart()
    {
        if (Busy)
            return false;
        if (NetworkServer.active || NetworkClient.active)
        {
            Debug.LogWarning("Stop the current session before hosting or joining another.", this);
            return false;
        }
        return true;
    }

    // The scene may be left (or Play Mode stopped) while waiting on Unity Services.
    private bool StillWanted() => this != null && Instance == this && !applicationQuitting && !MenuLaunch.ReturningToMenu;

    private void Fail(string notice, Exception exception)
    {
        LastError = exception.Message;
        Debug.LogWarning($"{notice} {exception.Message}", this);
        if (this == null || Instance != this)
            return;
        if (MenuLaunch.FromMenu)
        {
            MenuLaunch.SetNotice(notice);
            MenuLaunch.ReturnToMenu();
        }
    }

    private void OnGUI()
    {
        if (Instance != this || MenuLaunch.FromMenu)
            return;
        GUILayout.BeginArea(new Rect(Screen.width - 330, 10, 320, 120), GUI.skin.box);
        if (!string.IsNullOrEmpty(JoinCode))
        {
            GUILayout.Label($"Relay join code: {JoinCode}");
        }
        else if (Busy)
        {
            GUILayout.Label("Contacting Unity Relay...");
        }
        else if (!NetworkServer.active && !NetworkClient.active)
        {
            if (GUILayout.Button("Host (Unity Relay)"))
                HostWithRelay();
            GUILayout.BeginHorizontal();
            debugCode = GUILayout.TextField(debugCode, MaxJoinCodeLength, GUILayout.Width(150));
            if (GUILayout.Button("Join code"))
                JoinWithRelay(debugCode);
            GUILayout.EndHorizontal();
        }
        else
        {
            GUILayout.Label("Direct UDP session (no join code).");
        }
        if (!string.IsNullOrEmpty(LastError))
            GUILayout.Label(LastError);
        GUILayout.EndArea();
    }

    private void OnApplicationQuit()
    {
        applicationQuitting = true;
        Shutdown();
    }

    /// <summary>True once the application has started quitting (leaving then must not load the menu).</summary>
    public static bool ApplicationQuitting => applicationQuitting;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        applicationQuitting = false;
        Instance = null;
    }

    private void OnDestroy() => Shutdown();

    private void Shutdown()
    {
        if (Instance != this)
            return;
        if (manager != null)
        {
            if (manager.mode == NetworkManagerMode.Host)
                manager.StopHost();
            else
            {
                if (NetworkClient.active)
                    manager.StopClient();
                if (NetworkServer.active)
                    manager.StopServer();
            }
        }
        Instance = null;
    }
}
