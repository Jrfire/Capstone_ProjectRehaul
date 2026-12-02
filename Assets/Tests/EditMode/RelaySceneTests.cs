using System.Linq;
using Mirror;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

public sealed class RelaySceneTests
{
    [Test]
    public void BaseHasRelayTransportSixSpawnsAndAJoinCodeTerminal()
    {
        Scene scene = EditorSceneManager.OpenScene("Assets/Scenes/Base.unity", OpenSceneMode.Additive);
        try
        {
            GameObject[] roots = scene.GetRootGameObjects();
            NetworkManager[] managers = roots.SelectMany(root => root.GetComponentsInChildren<NetworkManager>(true)).ToArray();
            Assert.That(managers.Length, Is.EqualTo(1));
            NetworkManager manager = managers[0];
            Assert.That(manager.name, Is.EqualTo("NetworkManager"));
            Assert.That(manager, Is.TypeOf<SteamNetworkManager>());
            Assert.That(manager.GetComponent<NetworkManagerHUD>().enabled, Is.True);
            Assert.That(manager.GetComponent<RelaySession>().enabled, Is.True);
            Assert.That(manager.transport, Is.SameAs(manager.GetComponent<RelayTransport>()));
            Assert.That(manager.GetComponents<Transport>().Length, Is.EqualTo(1));
            Assert.That(manager.maxConnections, Is.EqualTo(6));
            Assert.That(manager.autoCreatePlayer, Is.True);
            Assert.That(manager.playerSpawnMethod, Is.EqualTo(PlayerSpawnMethod.RoundRobin));
            Assert.That(manager.playerPrefab,
                Is.EqualTo(AssetDatabase.LoadAssetAtPath<GameObject>("Assets/PREFABS/NetworkPlayer.prefab")));
            Assert.That(manager.onlineScene, Is.Null.Or.Empty);
            Assert.That(manager.offlineScene, Is.Null.Or.Empty);

            GameObject points = roots.Single(root => root.name == "SpawnPoints");
            Assert.That(points.GetComponent<PlayerSpawnPoints>(), Is.Not.Null);
            Assert.That(points.transform.childCount, Is.EqualTo(6));
            for (int index = 0; index < points.transform.childCount; index++)
            {
                Transform point = points.transform.GetChild(index);
                Assert.That(point.gameObject.activeSelf, Is.True);
                for (int other = index + 1; other < points.transform.childCount; other++)
                    Assert.That(Vector3.Distance(point.position, points.transform.GetChild(other).position),
                        Is.GreaterThan(0.7f), "Player capsules must not overlap at their initial spawns.");
            }

            InviteCodeInteractable terminal = roots.SelectMany(root =>
                root.GetComponentsInChildren<InviteCodeInteractable>(true)).Single();
            Assert.That(terminal.GetComponent<Collider>().isTrigger, Is.False);
            Camera[] cameras = roots.SelectMany(root => root.GetComponentsInChildren<Camera>(true)).ToArray();
            Assert.That(cameras.Where(camera => camera.GetComponentInParent<NetworkIdentity>() == null), Is.Empty);
            Assert.That(cameras.Where(camera => camera.gameObject.activeInHierarchy), Is.Empty);
            Assert.That(roots.SelectMany(root => root.GetComponentsInChildren<AudioListener>(true))
                .Where(listener => listener.gameObject.activeInHierarchy), Is.Empty);
        }
        finally
        {
            EditorSceneManager.CloseScene(scene, true);
        }
    }

    [Test]
    public void InteractIsAnEKeyButtonAndThePlayerPrefabReferencesIt()
    {
        InputActionAsset input = AssetDatabase.LoadAssetAtPath<InputActionAsset>("Assets/InputSystem_Actions.inputactions");
        InputAction action = input.FindAction("Player/Interact", true);
        Assert.That(action.type, Is.EqualTo(InputActionType.Button));
        Assert.That(action.bindings.Select(binding => binding.path), Is.EqualTo(new[] { "<Keyboard>/e", "" }),
            "E, plus an empty alternate slot the player can bind in Controls.");
        Assert.That(input.FindAction("Player/Use", false), Is.Null);
        Assert.That(input.FindAction("Player/Jump", false), Is.Null);
        Assert.That(input.FindAction("Player/Crouch", false), Is.Null);
        Assert.That(input.FindAction("Player/UseItem", true).bindings.Select(binding => binding.path), Does.Contain("<Mouse>/leftButton"),
            "Left mouse uses / attacks with the held item.");
        Assert.That(action.interactions, Is.Empty);

        GameObject player = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/PREFABS/NetworkPlayer.prefab");
        var interaction = new SerializedObject(player.GetComponent<PlayerInteraction>());
        Assert.That(interaction.FindProperty("inputActions").objectReferenceValue, Is.EqualTo(input));
        Camera camera = (Camera)interaction.FindProperty("playerCamera").objectReferenceValue;
        Assert.That(camera.transform.IsChildOf(player.transform), Is.True);
        Assert.That(interaction.FindProperty("useDistance").floatValue, Is.EqualTo(3.5f));
    }

    [TestCase("ABC123", "ABC123")]
    [TestCase("  abc123 ", "ABC123")]
    [TestCase("AB12CD34", "AB12CD34")]
    [TestCase(null, null)]
    [TestCase("", null)]
    [TestCase("AB12", null)]
    [TestCase("ABC-123", null)]
    [TestCase("ABC 123", null)]
    [TestCase("ABCDEFGHIJKLM", null)]
    public void JoinCodesAreTrimmedUpperCasedAndValidated(string value, string expected)
    {
        Assert.That(RelaySession.TryNormalizeJoinCode(value, out string code), Is.EqualTo(expected != null));
        Assert.That(code, Is.EqualTo(expected));
    }

    [Test]
    public void MainMenuHasJoinPopupProfilesVersionAndSensitivity()
    {
        Scene scene = EditorSceneManager.OpenScene("Assets/Scenes/MainMenu.unity", OpenSceneMode.Additive);
        try
        {
            MainMenuScreen screen = scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<MainMenuScreen>(true)).Single();
            var so = new SerializedObject(screen);
            foreach (string field in new[] { "joinPanel", "joinCodeField", "joinConnectButton", "joinBackButton", "joinStatusText", "versionText" })
                Assert.That(so.FindProperty(field).objectReferenceValue, Is.Not.Null, field);
            Assert.That(so.FindProperty("nameField"), Is.Null, "Names come from profiles now.");
            var version = (Text)so.FindProperty("versionText").objectReferenceValue;
            Assert.That(version.rectTransform.anchorMin, Is.EqualTo(Vector2.zero), "The version sits bottom left.");

            ProfileMenu profiles = screen.GetComponent<ProfileMenu>();
            Assert.That(profiles, Is.Not.Null);
            var profileSo = new SerializedObject(profiles);
            foreach (string field in new[] { "profileButton", "profileButtonText", "profilesPopup", "newButton", "renameButton",
                         "deleteButton", "deleteText", "closeButton", "namePopup", "nameTitleText", "nameInput",
                         "nameConfirmButton", "nameCancelButton", "nameStatusText" })
                Assert.That(profileSo.FindProperty(field).objectReferenceValue, Is.Not.Null, field);
            SerializedProperty rows = profileSo.FindProperty("profileRows");
            Assert.That(rows.arraySize, Is.EqualTo(PlayerProfiles.MaxProfiles));
            for (int index = 0; index < rows.arraySize; index++)
                Assert.That(rows.GetArrayElementAtIndex(index).objectReferenceValue, Is.Not.Null);
            var button = (Button)profileSo.FindProperty("profileButton").objectReferenceValue;
            Assert.That(((RectTransform)button.transform).anchorMin, Is.EqualTo(new Vector2(1f, 0f)), "The profile button sits bottom right.");
            Assert.That(scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<ServicesBootstrap>(true)).Count(), Is.EqualTo(1));
        }
        finally
        {
            EditorSceneManager.CloseScene(scene, true);
        }

        var settings = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/PREFABS/SettingsPanel.prefab").GetComponent<SettingsPanel>();
        var settingsSo = new SerializedObject(settings);
        var slider = (Slider)settingsSo.FindProperty("mouseSensitivitySlider").objectReferenceValue;
        Assert.That(slider, Is.Not.Null);
        Assert.That(settingsSo.FindProperty("mouseSensitivityValueText").objectReferenceValue, Is.Not.Null);
        Assert.That(slider.transform.IsChildOf((Transform)settingsSo.FindProperty("bindingRowParent").objectReferenceValue), Is.True,
            "Mouse Sensitivity is on the Controls page.");
    }
}
