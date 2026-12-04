using UnityEngine;

/// <summary>
/// The base's invite board: the interact key copies the session's Unity Relay join code to the clipboard so it can be
/// pasted to friends (they type it under Play > Join). Its <see cref="Nametag"/> reads
/// "Press [key] to get code invite." (the player's current Interact binding) and, for
/// <see cref="CopiedMessageSeconds"/> after copying, "Copied Code: CODE".
/// </summary>
[DisallowMultipleComponent]
public sealed class InviteCodeInteractable : Interactable
{
    public const string NoCodeMessage = "No join code (not an online session)";
    public const string InviteFormat = "Press [{0}] to get code invite.";
    public const string CopiedFormat = "Copied Code: {0}";

    [SerializeField, Min(0.1f), Tooltip("Seconds the nametag shows \"Copied Code: CODE\" after copying.")]
    private float copiedMessageSeconds = 4f;

    private Nametag nametag;
    private float copiedUntil = float.NegativeInfinity;
    private string copiedCode;
    private bool noCodeShown;

    public static string CurrentCode => RelaySession.Instance != null ? RelaySession.Instance.JoinCode : null;

    public float CopiedMessageSeconds => copiedMessageSeconds;

    // The nametag carries the whole message, so there is no separate prompt line.
    public override string Prompt => string.Empty;

    /// <summary>What the board's nametag currently reads.</summary>
    public string NametagText
    {
        get
        {
            if (Time.unscaledTime < copiedUntil)
                return noCodeShown ? NoCodeMessage : string.Format(CopiedFormat, copiedCode);
            return string.Format(InviteFormat, PlayerInteraction.LocalInteractKey);
        }
    }

    private void OnEnable() => HookNametag();

    // Also in Start, for a Nametag added after this component.
    private void Start() => HookNametag();

    private void HookNametag()
    {
        if (nametag == null)
        {
            nametag = GetComponent<Nametag>();
            if (nametag == null)
                nametag = GetComponentInChildren<Nametag>(true);
        }
        if (nametag != null)
            nametag.Override = () => NametagText;
    }

    private void OnDisable()
    {
        if (nametag != null)
            nametag.Override = null;
    }

    // Readied players wait at the jeepney.
    public override bool CanInteract(PlayerInteraction interactor) => !PlayerPersistence.LocalReadied;

    public override void Interact(PlayerInteraction interactor) => CopyJoinCode();

    /// <summary>Copies the join code to the system clipboard; false when there is none.</summary>
    public bool CopyJoinCode()
    {
        string code = CurrentCode;
        copiedUntil = Time.unscaledTime + copiedMessageSeconds;
        noCodeShown = string.IsNullOrEmpty(code);
        if (noCodeShown)
        {
            Debug.LogWarning("This session has no Unity Relay join code (hosted directly or offline).", this);
            return false;
        }
        copiedCode = code;
        GUIUtility.systemCopyBuffer = code;
        Debug.Log($"Copied join code {code} to the clipboard.", this);
        return true;
    }
}