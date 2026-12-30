using UnityEngine;

/// <summary>Visual drift of the cloud map relative to the rotating Earth.</summary>
[DisallowMultipleComponent, RequireComponent(typeof(MeshRenderer))]
public sealed class EarthCloudDrift : MonoBehaviour
{
    [SerializeField] private BodyRuntimeCoordinator clock;

    private static readonly int DriftId = Shader.PropertyToID("_CloudDrift");
    private MeshRenderer surface;
    private MaterialPropertyBlock properties;
    private double lastSeconds = double.NaN;

    private void Awake()
    {
        surface = GetComponent<MeshRenderer>();
        properties = new MaterialPropertyBlock();
    }

    private void LateUpdate()
    {
        if (!clock) return;
        double seconds = clock.SimulationTimeSeconds;
        if (seconds == lastSeconds) return;

        surface.GetPropertyBlock(properties);
        properties.SetVector(DriftId, OffsetsAt(seconds));
        surface.SetPropertyBlock(properties);
        lastSeconds = seconds;
    }

    // Longitude increases with U. To move a feature east, sample west of the pixel.
    // Reduce each phase in double precision before sending it to the GPU.
    internal static Vector4 OffsetsAt(double seconds)
    {
        const double westDegreesPerDay = 3;
        const double eastDegreesPerDay = 5;
        double days = seconds / 86400.0;
        return new Vector4((float)(days * westDegreesPerDay / 360 % 1),
            (float)(-days * eastDegreesPerDay / 360 % 1), 0, 0);
    }
}
