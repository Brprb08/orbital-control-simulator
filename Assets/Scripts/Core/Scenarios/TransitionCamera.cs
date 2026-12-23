using UnityEngine;

// Lives outside both scene root sets while an additive load suspends the old camera.
internal static class TransitionCamera
{
    private static Camera cover;
    internal static void Begin()
    {
        if (cover) return;
        var go = new GameObject("Loading backdrop");
        Object.DontDestroyOnLoad(go);
        cover = go.AddComponent<Camera>();
        cover.depth = -1000;
        cover.cullingMask = 0;
        cover.clearFlags = CameraClearFlags.SolidColor;
        cover.backgroundColor = new Color(.01f,.035f,.055f);
    }

    internal static void End()
    {
        if (cover) Object.Destroy(cover.gameObject);
        cover = null;
    }
}
