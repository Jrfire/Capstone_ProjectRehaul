using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

/// <summary>
/// The main menu (MainMenu scene): Play (Host = choose one of the <see cref="SaveSystem.SlotCount"/> save slots, then
/// Play or Delete it, from the active <see cref="PlayerProfiles"/> profile; Join = a popup asking for the host's Unity Relay join code),
/// Settings (the shared <see cref="SettingsPanel"/>) and Quit. Profiles are handled by <see cref="ProfileMenu"/>. A pending
/// <see cref="MenuLaunch.TakeNotice"/> message (kicked, host disconnected) is shown on arrival.
/// </summary>
[DisallowMultipleComponent]
public sealed class MainMenuScreen : MonoBehaviour
{
    [Header("Panels")]
    [SerializeField] private GameObject mainPanel;
    [SerializeField] private GameObject playPanel;
    [SerializeField] private GameObject savesPanel;
    [SerializeField] private GameObject slotActionsPanel;
    [SerializeField] private GameObject joinPanel;

    [Header("Main")]
    [SerializeField] private Button playButton;
    [SerializeField] private Button settingsButton;
    [SerializeField] private Button quitButton;

    [Header("Play")]
    [SerializeField] private Button hostButton;
    [SerializeField] private Button joinButton;
    [SerializeField] private Button playBackButton;
    [SerializeField, Tooltip("Shows Unity Services problems.")]
    private Text playStatusText;

    [Header("Join popup (shown over the Play panel)")]
    [SerializeField] private InputField joinCodeField;
    [SerializeField] private Button joinConnectButton;
    [SerializeField] private Button joinBackButton;
    [SerializeField] private Text joinStatusText;
    [SerializeField] private string invalidCodeMessage = "Enter the host's join code (6 letters/numbers).";

    [Header("Save slots")]
    [SerializeField] private Button[] slotButtons = new Button[SaveSystem.SlotCount];
    [SerializeField] private Text[] slotTexts = new Text[SaveSystem.SlotCount];
    [SerializeField] private Button savesBackButton;
    [SerializeField] private Text slotTitleText;
    [SerializeField] private Button slotPlayButton;
    [SerializeField] private Button slotDeleteButton;
    [SerializeField] private Text slotDeleteText;
    [SerializeField] private Button slotBackButton;

    [Header("Settings")]
    [SerializeField, Tooltip("Nested SettingsPanel prefab; its Back returns to the main panel.")]
    private SettingsPanel settings;

    [Header("Notice")]
    [SerializeField, Tooltip("Shown when the game returned here for a reason (kicked, host disconnected).")]
    private GameObject noticePanel;
    [SerializeField] private Text noticeText;
    [SerializeField] private Button noticeOkButton;

    [Header("Version")]
    [SerializeField, Tooltip("Bottom-left label; {0} = Application.version (Project Settings > Player > Version).")]
    private Text versionText;
    [SerializeField] private string versionFormat = "v{0}";

    [Header("Loading")]
    [SerializeField, Min(0.05f), Tooltip("Seconds to fade to black before the game loads (and to fade back in).")]
    private float loadFadeSeconds = 0.8f;

    private int selectedSlot = -1;
    private bool deleteArmed;

    public int SelectedSlot => selectedSlot;

    private void Awake()
    {
        Bind(playButton, ShowPlay);
        Bind(settingsButton, ShowSettings);
        Bind(quitButton, Quit);
        Bind(hostButton, ShowSaves);
        Bind(joinButton, ShowJoin);
        Bind(playBackButton, ShowMain);
        Bind(joinConnectButton, ConnectWithCode);
        Bind(joinBackButton, ShowPlay);
        if (joinCodeField != null)
        {
            joinCodeField.characterLimit = RelaySession.MaxJoinCodeLength;
            joinCodeField.onSubmit.AddListener(_ => ConnectWithCode());
        }
        for (int index = 0; index < slotButtons.Length; index++)
        {
            int slot = index;
            Bind(slotButtons[index], () => SelectSlot(slot));
        }
        Bind(savesBackButton, ShowPlay);
        Bind(slotPlayButton, PlaySelectedSlot);
        Bind(slotDeleteButton, DeleteSelectedSlot);
        Bind(slotBackButton, ShowSaves);
        Bind(noticeOkButton, HideNotice);
        if (settings != null)
            settings.BackRequested += ShowMain;
    }

    private void OnEnable()
    {
        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;
        if (versionText != null)
            versionText.text = string.Format(versionFormat, Application.version);
        PlayerProfiles.Changed += OnProfilesChanged;
        ShowMain();
        HideNotice();
        ShowNotice(MenuLaunch.TakeNotice());
    }

    private void OnDisable() => PlayerProfiles.Changed -= OnProfilesChanged;

    /// <summary>Save slots belong to the profile, so a profile switch shows the new profile's slots.</summary>
    private void OnProfilesChanged()
    {
        if (slotActionsPanel != null && slotActionsPanel.activeSelf)
            ShowSaves();
        else if (savesPanel != null && savesPanel.activeSelf)
            RefreshSlots();
    }

    public string VersionText => versionText != null ? versionText.text : null;

    private void OnDestroy()
    {
        if (settings != null)
            settings.BackRequested -= ShowMain;
    }

    private static void Bind(Button button, UnityEngine.Events.UnityAction action)
    {
        if (button != null)
            button.onClick.AddListener(action);
    }

    private GameObject SettingsObject => settings != null ? settings.gameObject : null;
    private GameObject[] Panels => new[] { mainPanel, playPanel, savesPanel, slotActionsPanel, SettingsObject };

    // ---------------------------------------------------------------- navigation

    private void ShowOnly(GameObject panel)
    {
        if (settings != null)
            settings.CancelRebind();
        foreach (GameObject candidate in Panels)
        {
            if (candidate != null)
                candidate.SetActive(candidate == panel);
        }
        if (joinPanel != null)
            joinPanel.SetActive(false);
    }

    public void ShowMain() => ShowOnly(mainPanel);

    public void ShowPlay()
    {
        ShowOnly(playPanel);
        SetStatus(ServicesStatus());
    }

    public void ShowJoin()
    {
        ShowOnly(playPanel);
        if (joinPanel == null)
            return;
        joinPanel.SetActive(true);
        if (joinCodeField != null)
            joinCodeField.SetTextWithoutNotify(string.Empty);
        SetJoinStatus(ServicesStatus());
        if (joinCodeField != null)
            joinCodeField.ActivateInputField();
    }

    private static string ServicesStatus()
    {
        if (ServicesBootstrap.Ready)
            return string.Empty;
        return ServicesBootstrap.Initializing ? "Connecting to Unity Services..." : ServicesBootstrap.FailureMessage;
    }

    private bool servicesWereInitializing;

    private void Update()
    {
        bool initializing = ServicesBootstrap.Initializing;
        if (initializing == servicesWereInitializing)
            return;
        servicesWereInitializing = initializing;
        if (playPanel != null && playPanel.activeSelf)
            SetStatus(ServicesStatus());
        if (joinPanel != null && joinPanel.activeSelf)
            SetJoinStatus(ServicesStatus());
    }

    public void ShowSaves()
    {
        ShowOnly(savesPanel);
        RefreshSlots();
    }

    public void ShowSettings()
    {
        ShowOnly(SettingsObject);
        if (settings != null)
            settings.Show();
    }

    public GameObject ActivePanel
    {
        get
        {
            if (joinPanel != null && joinPanel.activeSelf)
                return joinPanel;
            foreach (GameObject candidate in Panels)
            {
                if (candidate != null && candidate.activeSelf)
                    return candidate;
            }
            return null;
        }
    }

    private void SetStatus(string message)
    {
        if (playStatusText != null)
            playStatusText.text = message ?? string.Empty;
    }

    private void SetJoinStatus(string message)
    {
        if (joinStatusText != null)
            joinStatusText.text = message ?? string.Empty;
    }

    public string JoinStatus => joinStatusText != null ? joinStatusText.text : null;

    private void Quit()
    {
#if UNITY_EDITOR
        UnityEditor.EditorApplication.isPlaying = false;
#else
        Application.Quit();
#endif
    }

    /// <summary>Validates the typed code, then fades out and loads the game, which joins through Unity Relay.</summary>
    public void ConnectWithCode()
    {
        if (LoadFade.Active != null || joinCodeField == null)
            return;
        if (!RelaySession.TryNormalizeJoinCode(joinCodeField.text, out string code))
        {
            SetJoinStatus(invalidCodeMessage);
            return;
        }
        joinCodeField.SetTextWithoutNotify(code);
        LoadFade.Run(() => MenuLaunch.JoinCode(code), loadFadeSeconds, loadFadeSeconds);
    }

    // ---------------------------------------------------------------- save slots

    public void RefreshSlots()
    {
        for (int index = 0; index < slotTexts.Length; index++)
        {
            if (slotTexts[index] != null)
                slotTexts[index].text = SaveSystem.Describe(index);
        }
    }

    public void SelectSlot(int slot)
    {
        if (!SaveSystem.IsValidSlot(slot))
            return;
        selectedSlot = slot;
        deleteArmed = false;
        ShowOnly(slotActionsPanel);
        if (slotTitleText != null)
            slotTitleText.text = SaveSystem.Describe(slot);
        if (slotDeleteButton != null)
            slotDeleteButton.interactable = SaveSystem.Exists(slot);
        if (slotDeleteText != null)
            slotDeleteText.text = "Delete";
    }

    public void PlaySelectedSlot()
    {
        if (!SaveSystem.IsValidSlot(selectedSlot) || LoadFade.Active != null)
            return;
        int slot = selectedSlot;
        LoadFade.Run(() => MenuLaunch.Host(slot), loadFadeSeconds, loadFadeSeconds);
    }

    /// <summary>First press arms the button ("Confirm Delete"), the second deletes the file.</summary>
    public void DeleteSelectedSlot()
    {
        if (!SaveSystem.Exists(selectedSlot))
            return;
        if (!deleteArmed)
        {
            deleteArmed = true;
            if (slotDeleteText != null)
                slotDeleteText.text = "Confirm Delete";
            return;
        }
        SaveSystem.Delete(selectedSlot);
        ShowSaves();
    }

    // ---------------------------------------------------------------- settings (forwarded for tests and tools)

    public SettingsPanel Settings => settings;
    public bool IsRebinding => settings != null && settings.IsRebinding;
    public int BindingRowCount => settings != null ? settings.BindingRowCount : 0;
    public InputActionAsset RuntimeActions => settings != null ? settings.RuntimeActions : null;
    public void ApplyRebind(int rowIndex, string path) => settings?.ApplyRebind(rowIndex, path);
    public string BindingText(int rowIndex) => settings != null ? settings.BindingText(rowIndex) : null;
    public void ResetBindings() => settings?.ResetBindings();
    public void StartRebind(int rowIndex) => settings?.StartRebind(rowIndex);

    // ---------------------------------------------------------------- notice

    /// <summary>Shows a message (e.g. why the game ended) over the menu until OK is pressed.</summary>
    public void ShowNotice(string message)
    {
        if (noticePanel == null || string.IsNullOrEmpty(message))
            return;
        if (noticeText != null)
            noticeText.text = message;
        noticePanel.SetActive(true);
        noticePanel.transform.SetAsLastSibling();
    }

    public void HideNotice()
    {
        if (noticePanel != null)
            noticePanel.SetActive(false);
    }

    public bool NoticeShown => noticePanel != null && noticePanel.activeSelf;
    public string NoticeMessage => noticeText != null ? noticeText.text : null;
}
