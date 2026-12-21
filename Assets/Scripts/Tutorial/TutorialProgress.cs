using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using TMPro;
using static RequirementType;

/// <summary>Preserve completed practice across pages, but never count typing as flight input.</summary>
internal sealed class TutorialProgress
{
    private readonly HashSet<RequirementType> completed = new();
    public bool Done(RequirementType action) => completed.Contains(action);

    public void Reset() => completed.Clear();

    public bool Record(RequirementType action, bool observed)
        => observed && completed.Add(action);

    public static bool CameraAction(RequirementType action, CameraMovement camera)
    {
        if (!camera) return false;
        if (action == RotateViewRMB) return camera.RotatedThisFrame;
        if (action == ZoomScroll) return camera.ZoomedThisFrame;
        if (!camera.IsFreeCamMode) return false;
        if (action == SwitchToFreeCam) return true;
        if (EventSystem.current?.currentSelectedGameObject?.GetComponentInParent<TMP_InputField>()) return false;

        return action switch
        {
            MoveFree => Input.GetKey(KeyCode.W) || Input.GetKey(KeyCode.A) ||
                        Input.GetKey(KeyCode.S) || Input.GetKey(KeyCode.D),
            RotateViewRMBFree => Input.GetMouseButton(1) &&
                (Input.GetAxis("Mouse X") != 0 || Input.GetAxis("Mouse Y") != 0),
            _ => false
        };
    }
}
