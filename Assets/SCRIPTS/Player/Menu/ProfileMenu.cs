using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Main menu profiles (bottom right): <see cref="profileButton"/> shows the active profile and opens the profiles popup
/// (switch, new, rename, delete). Each profile has its own save slots and its name is the online username. With no
/// profile (first launch, or the last one deleted) the name popup opens and cannot be cancelled.
/// </summary>
[DisallowMultipleComponent]
public sealed class ProfileMenu : MonoBehaviour
{
    [Header("Corner button")]
    [SerializeField] private Button profileButton;
    [SerializeField] private Text profileButtonText;
    [SerializeField, Tooltip("{0} = the active profile's name.")]
    private string profileButtonFormat = "Profile: {0}";

    [Header("Profiles popup")]
    [SerializeField] private GameObject profilesPopup;
    [SerializeField, Tooltip("One button per possible profile (PlayerProfiles.MaxProfiles); unused ones hide.")]
    private Button[] profileRows = new Button[PlayerProfiles.MaxProfiles];
    [SerializeField] private Button newButton;
    [SerializeField] private Button renameButton;
    [SerializeField] private Button deleteButton;
    [SerializeField] private Text deleteText;
    [SerializeField] private Button closeButton;
    [SerializeField] private Color activeRowColor = new Color(0.75f, 0.1f, 0.08f, 0.8f);

    [Header("Name popup")]
    [SerializeField] private GameObject namePopup;
    [SerializeField] private Text nameTitleText;
    [SerializeField] private InputField nameInput;
    [SerializeField] private Button nameConfirmButton;
    [SerializeField] private Button nameCancelButton;
    [SerializeField] private Text nameStatusText;
    [SerializeField] private string firstProfileTitle = "Create your profile";
    [SerializeField] private string newProfileTitle = "New profile";
    [SerializeField] private string renameTitle = "Rename profile";

    private enum NameMode
    {
        Create,
        Rename,
    }

    private NameMode nameMode;
    private bool deleteArmed;
    private readonly List<Color> rowBaseColors = new List<Color>();

    public bool ProfilesOpen => profilesPopup != null && profilesPopup.activeSelf;
    public bool NamePromptOpen => namePopup != null && namePopup.activeSelf;
    /// <summary>True while a popup blocks the rest of the menu.</summary>
    public bool Blocking => ProfilesOpen || NamePromptOpen;
    public string NameStatus => nameStatusText != null ? nameStatusText.text : null;
    public string ButtonText => profileButtonText != null ? profileButtonText.text : null;

    private void Awake()
    {
        Bind(profileButton, OpenProfiles);
        Bind(newButton, () => OpenNamePrompt(NameMode.Create));
        Bind(renameButton, () => OpenNamePrompt(NameMode.Rename));
        Bind(deleteButton, DeleteActive);
        Bind(closeButton, CloseProfiles);
        Bind(nameConfirmButton, ConfirmName);
        Bind(nameCancelButton, CancelName);
        for (int index = 0; index < profileRows.Length; index++)
        {
            int row = index;
            Bind(profileRows[index], () => SelectRow(row));
            Image image = profileRows[index] != null ? profileRows[index].targetGraphic as Image : null;
            rowBaseColors.Add(image != null ? image.color : Color.clear);
        }
        if (nameInput != null)
        {
            nameInput.characterLimit = PlayerName.MaxLength;
            nameInput.onSubmit.AddListener(_ => ConfirmName());
        }
    }

    private void OnEnable()
    {
        PlayerProfiles.Changed += Refresh;
        if (profilesPopup != null)
            profilesPopup.SetActive(false);
        if (namePopup != null)
            namePopup.SetActive(false);
        Refresh();
        if (!PlayerProfiles.HasProfile)
            OpenNamePrompt(NameMode.Create);
    }

    private void OnDisable() => PlayerProfiles.Changed -= Refresh;

    private static void Bind(Button button, UnityEngine.Events.UnityAction action)
    {
        if (button != null)
            button.onClick.AddListener(action);
    }

    private void Refresh()
    {
        string activeName = PlayerProfiles.ActiveName;
        if (profileButtonText != null)
            profileButtonText.text = string.IsNullOrEmpty(activeName) ? "No profile" : string.Format(profileButtonFormat, activeName);
        IReadOnlyList<ProfileData> profiles = PlayerProfiles.Profiles;
        ProfileData active = PlayerProfiles.Active;
        for (int index = 0; index < profileRows.Length; index++)
        {
            Button row = profileRows[index];
            if (row == null)
                continue;
            bool used = index < profiles.Count;
            row.gameObject.SetActive(used);
            if (!used)
                continue;
            Text label = row.GetComponentInChildren<Text>(true);
            if (label != null)
                label.text = profiles[index].name;
            bool isActive = profiles[index] == active;
            // The active row stays highlighted; the others reveal their background on hover.
            if (row.TryGetComponent(out HoverRevealGraphic reveal))
                reveal.enabled = !isActive;
            if (row.targetGraphic is Image image)
            {
                Color color = isActive ? activeRowColor : rowBaseColors[index];
                if (!isActive && reveal != null)
                    color.a = 0f;
                image.color = color;
            }
        }
        if (newButton != null)
            newButton.interactable = PlayerProfiles.CanCreate;
        if (renameButton != null)
            renameButton.interactable = active != null;
        if (deleteButton != null)
            deleteButton.interactable = active != null;
        if (deleteText != null)
            deleteText.text = deleteArmed ? "Confirm Delete" : "Delete";
    }

    // ---------------------------------------------------------------- profiles popup

    public void OpenProfiles()
    {
        if (NamePromptOpen && !PlayerProfiles.HasProfile)
            return;
        deleteArmed = false;
        if (namePopup != null)
            namePopup.SetActive(false);
        if (profilesPopup != null)
            profilesPopup.SetActive(true);
        Refresh();
    }

    public void CloseProfiles()
    {
        deleteArmed = false;
        if (profilesPopup != null)
            profilesPopup.SetActive(false);
    }

    public void SelectRow(int row)
    {
        IReadOnlyList<ProfileData> profiles = PlayerProfiles.Profiles;
        if (row < 0 || row >= profiles.Count)
            return;
        deleteArmed = false;
        PlayerProfiles.Select(profiles[row].id);
    }

    /// <summary>First press arms the button ("Confirm Delete"); the second deletes the active profile and its saves.</summary>
    public void DeleteActive()
    {
        ProfileData active = PlayerProfiles.Active;
        if (active == null)
            return;
        if (!deleteArmed)
        {
            deleteArmed = true;
            Refresh();
            return;
        }
        deleteArmed = false;
        PlayerProfiles.Delete(active.id);
        if (!PlayerProfiles.HasProfile)
        {
            CloseProfiles();
            OpenNamePrompt(NameMode.Create);
        }
    }

    // ---------------------------------------------------------------- name popup

    private void OpenNamePrompt(NameMode mode)
    {
        if (mode == NameMode.Create && !PlayerProfiles.CanCreate)
            return;
        if (mode == NameMode.Rename && !PlayerProfiles.HasProfile)
            return;
        nameMode = mode;
        deleteArmed = false;
        bool first = !PlayerProfiles.HasProfile;
        if (nameTitleText != null)
            nameTitleText.text = mode == NameMode.Rename ? renameTitle : first ? firstProfileTitle : newProfileTitle;
        if (nameInput != null)
        {
            string initial = mode == NameMode.Rename ? PlayerProfiles.ActiveName : first ? PlayerName.LegacyName : string.Empty;
            nameInput.SetTextWithoutNotify(initial ?? string.Empty);
        }
        SetNameStatus(first ? "This name is shown to other players." : string.Empty);
        if (nameCancelButton != null)
            nameCancelButton.gameObject.SetActive(!first);
        if (profilesPopup != null)
            profilesPopup.SetActive(false);
        if (namePopup != null)
            namePopup.SetActive(true);
        if (nameInput != null)
            nameInput.ActivateInputField();
    }

    /// <summary>Opens the name popup for a new profile (first launch or New).</summary>
    public void OpenCreatePrompt() => OpenNamePrompt(NameMode.Create);

    public void SetNameInput(string value)
    {
        if (nameInput != null)
            nameInput.text = value;
    }

    public void ConfirmName()
    {
        if (!NamePromptOpen || nameInput == null)
            return;
        string value = nameInput.text;
        string error = PlayerProfiles.ValidateName(value, nameMode == NameMode.Rename ? PlayerProfiles.Active?.id : null);
        if (error != null)
        {
            SetNameStatus(error);
            return;
        }
        bool done = nameMode == NameMode.Rename
            ? PlayerProfiles.Rename(PlayerProfiles.Active.id, value)
            : PlayerProfiles.Create(value) != null;
        if (!done)
        {
            SetNameStatus("Could not save the profile.");
            return;
        }
        bool reopenList = PlayerProfiles.Count > 1 || nameMode == NameMode.Rename;
        namePopup.SetActive(false);
        if (reopenList)
            OpenProfiles();
    }

    public void CancelName()
    {
        if (!PlayerProfiles.HasProfile)
            return;
        if (namePopup != null)
            namePopup.SetActive(false);
        OpenProfiles();
    }

    private void SetNameStatus(string message)
    {
        if (nameStatusText != null)
            nameStatusText.text = message ?? string.Empty;
    }
}
