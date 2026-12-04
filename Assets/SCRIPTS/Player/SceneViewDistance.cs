using UnityEngine;

/// <summary>
/// Overrides every PlayerCameraEffects camera's Far Clip Plane while this scene object is enabled
/// (e.g. large City maps). Pair it with a Volume profile whose Night Fog Max Distance and Density suit the range.
/// </summary>
[DisallowMultipleComponent]
public sealed class SceneViewDistance : MonoBehaviour
{
    [Min(1f), Tooltip("Camera Far Clip Plane used in this scene. Night Fog distance is capped by it.")]
    public float farClipPlane = 120f;

    private void OnEnable() => PlayerCameraEffects.FarClipOverride = farClipPlane;

    private void OnValidate()
    {
        if (isActiveAndEnabled && Application.isPlaying)
            PlayerCameraEffects.FarClipOverride = farClipPlane;
    }

    private void OnDisable()
    {
        if (Mathf.Approximately(PlayerCameraEffects.FarClipOverride, farClipPlane))
            PlayerCameraEffects.FarClipOverride = 0f;
    }
}
