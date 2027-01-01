using UnityEngine;
using System.Collections.Generic;

/// <summary>
/// Centralizes visibility control for prediction, origin, and apogee/perigee lines.
/// All spacecraft share the same trajectory renderer.
/// </summary>
public class LineVisibilityController : MonoBehaviour
{
    [Header("References - UI")]
    public TrajectoryRenderer centralTrajectoryRenderer;

    /// <summary>
    /// Line categories that can be toggled.
    /// </summary>
    public enum LineType
    {
        Prediction,
        Origin,
        ApogeePerigee
    }

    private readonly Dictionary<LineType, bool> lineVisibilityStates = new()
    {
        { LineType.Prediction, true },
        { LineType.Origin, true },
        { LineType.ApogeePerigee, true }
    };

    /// <summary>
    /// Binds the central trajectory renderer.
    /// </summary>
    public void Initialize(TrajectoryRenderer renderer)
    {
        centralTrajectoryRenderer = renderer;
    }

    /// <summary>
    /// Sets visibility for a given line type and propagates it to the central renderer.
    /// </summary>
    /// <param name="lineType">The line category to toggle.</param>
    /// <param name="isVisible">Whether the line should be visible.</param>
    public void SetLineVisibility(LineType lineType, bool isVisible)
    {
        if (lineVisibilityStates.ContainsKey(lineType))
        {
            lineVisibilityStates[lineType] = isVisible;

            if (centralTrajectoryRenderer != null)
            {
                bool currentPredictionState = lineVisibilityStates[LineType.Prediction];
                bool currentOriginState = lineVisibilityStates[LineType.Origin];
                bool currentApogeePerigeeState = lineVisibilityStates[LineType.ApogeePerigee];
                centralTrajectoryRenderer.SetLineVisibility(currentPredictionState, currentOriginState, currentApogeePerigeeState);
            }
            else
            {
                Debug.LogWarning("Central TrajectoryRenderer not found!");
            }

            Debug.Log($"LineVisibilityController: {lineType} Lines are now {(isVisible ? "Enabled" : "Disabled")}");
        }
        else
        {
            Debug.LogError($"LineVisibilityController: Attempted to toggle unknown LineType '{lineType}'.");
        }
    }

    public bool IsVisible(LineType lineType) =>
        lineVisibilityStates.TryGetValue(lineType, out bool visible) && visible;
}
