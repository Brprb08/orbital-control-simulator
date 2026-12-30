using System.Collections.Generic;
using static RequirementType;

/// <summary>Preserve completed practice across pages, but never count typing as flight input.</summary>
internal sealed class TutorialProgress
{
    private readonly HashSet<RequirementType> completed = new();
    public bool Done(RequirementType action) => completed.Contains(action);

    public void Reset() => completed.Clear();

    public bool Record(RequirementType action, bool observed)
        => observed && completed.Add(action);

    public static bool CameraAction(RequirementType action, CameraMovement camera, FreeCamera free)
    {
        if (!camera) return false;
        return action switch
        {
            RotateViewRMB => camera.RotatedThisFrame,
            ZoomScroll => camera.ZoomedThisFrame,
            SwitchToFreeCam => camera.IsFreeCamMode,
            MoveFree => free && free.MovedHorizontally,
            RotateViewRMBFree => free && free.RotatedThisFrame,
            _ => false
        };
    }
}
