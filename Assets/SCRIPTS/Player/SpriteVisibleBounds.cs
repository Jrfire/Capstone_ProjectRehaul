using UnityEngine;

/// <summary>
/// Visible (non-transparent) area of a sprite, read from its Tight mesh vertices, so icons with wide transparent
/// margins can be sized by their artwork instead of their full image. Full Rect sprites return their whole rect.
/// </summary>
public static class SpriteVisibleBounds
{
    /// <summary>Visible bounds in sprite local units (relative to the pivot, like <see cref="Sprite.bounds"/>).</summary>
    public static Rect Local(Sprite sprite)
    {
        if (sprite == null)
            return Rect.zero;
        Vector2[] vertices = sprite.vertices;
        if (vertices == null || vertices.Length == 0)
        {
            Bounds b = sprite.bounds;
            return Rect.MinMaxRect(b.min.x, b.min.y, b.max.x, b.max.y);
        }
        Vector2 min = vertices[0];
        Vector2 max = vertices[0];
        for (int i = 1; i < vertices.Length; i++)
        {
            min = Vector2.Min(min, vertices[i]);
            max = Vector2.Max(max, vertices[i]);
        }
        return Rect.MinMaxRect(min.x, min.y, max.x, max.y);
    }

    /// <summary>Visible bounds as 0-1 fractions of the sprite's full rect (bottom-left origin).</summary>
    public static Rect Normalized(Sprite sprite)
    {
        if (sprite == null)
            return new Rect(0f, 0f, 1f, 1f);
        float ppu = sprite.pixelsPerUnit;
        Vector2 size = sprite.rect.size / ppu;
        if (size.x <= 0f || size.y <= 0f)
            return new Rect(0f, 0f, 1f, 1f);
        Vector2 pivot = sprite.pivot / ppu;
        Rect local = Local(sprite);
        Rect normalized = Rect.MinMaxRect(
            (local.xMin + pivot.x) / size.x, (local.yMin + pivot.y) / size.y,
            (local.xMax + pivot.x) / size.x, (local.yMax + pivot.y) / size.y);
        return normalized.width > 0.0001f && normalized.height > 0.0001f ? normalized : new Rect(0f, 0f, 1f, 1f);
    }

    /// <summary>
    /// Anchors that stretch a full-sprite Image so its visible artwork fills a centred box of
    /// <paramref name="fill"/> (0-1) of a parent with aspect <paramref name="parentAspect"/> (width / height),
    /// keeping the artwork's aspect ratio.
    /// </summary>
    public static void FitAnchors(Sprite sprite, float fill, float parentAspect, out Vector2 anchorMin, out Vector2 anchorMax)
    {
        Rect visible = Normalized(sprite);
        Vector2 full = sprite != null ? sprite.rect.size : Vector2.one;
        if (full.x <= 0f || full.y <= 0f)
            full = Vector2.one;
        parentAspect = parentAspect > 0.0001f ? parentAspect : 1f;
        // Visible artwork size in parent-normalized units at scale 1 (height-relative).
        float visibleW = visible.width * full.x / full.y / parentAspect;
        float visibleH = visible.height;
        float scale = Mathf.Clamp01(fill) / Mathf.Max(visibleW, visibleH);
        float fullW = full.x / full.y / parentAspect * scale;
        float fullH = scale;
        anchorMin = new Vector2(0.5f - visible.center.x * fullW, 0.5f - visible.center.y * fullH);
        anchorMax = anchorMin + new Vector2(fullW, fullH);
    }
}
