using System;

/// <summary>Camera state and events for observers that never move the camera.</summary>
public interface ICameraTracker
{
    CameraMode Mode { get; }
    bool IsFree { get; }
    bool IsEarthView { get; }
    bool HasPreviousEarthTarget { get; }
    NBody CurrentBody { get; }

    event Action<CameraMode> OnModeChanged;
    event Action<NBody> OnTrackedBodyChanged;
}
