using UnityEngine;

/// <summary>
/// Provides utility functions for clamping and normalizing angles,
/// and for calculating camera distance based on object radius.
/// </summary>
public static class CameraCalculations
{
    // Each edge defines a different frustum plane when panels cover one side.
    // "local" is the sphere's offset from the focus in camera axes.
    internal static float RangeToFit(Camera camera, Vector3 local, float radius, Rect area)
    {
        float vertical = Mathf.Tan(camera.fieldOfView * Mathf.Deg2Rad * .5f);
        float horizontal = vertical * camera.aspect;
        float ToPlane(float slope, float side)
        {
            slope = Mathf.Max(.01f, slope);
            return (radius * Mathf.Sqrt(1 + slope * slope) + side) / slope;
        }
        float width = Mathf.Max(ToPlane(horizontal * (1 - 2 * area.xMin), -local.x),
            ToPlane(horizontal * (2 * area.xMax - 1), local.x));
        float height = Mathf.Max(ToPlane(vertical * (1 - 2 * area.yMin), -local.y),
            ToPlane(vertical * (2 * area.yMax - 1), local.y));
        return Mathf.Max(width, height) - local.z;
    }

    /// <summary>
    /// Clamps an angle between a minimum and maximum value.
    /// </summary>
    /// <param name="angle">The angle to clamp.</param>
    /// <param name="min">Minimum allowable angle.</param>
    /// <param name="max">Maximum allowable angle.</param>
    /// <returns>The clamped angle.</returns>
    public static float ClampAngle(float angle, float min, float max)
    {
        angle = NormalizeAngle(angle);
        return Mathf.Clamp(angle, min, max);
    }

    /// <summary>
    /// Normalizes an angle to be within the range -180 to 180 degrees.
    /// </summary>
    /// <param name="angle">The angle to normalize.</param>
    /// <returns>The normalized angle.</returns>
    public static float NormalizeAngle(float angle)
    {
        while (angle > 180f) angle -= 360f;
        while (angle < -180f) angle += 360f;
        return angle;
    }

    /// <summary>
    /// Calculates the minimum camera distance based on the object's radius.
    /// </summary>
    /// <param name="radius">Radius of the object being tracked.</param>
    /// <returns>The minimum camera distance.</returns>
    public static float CalculateMinDistance(float radius)
    {
        if (radius <= 0.5f)
        {
            return Mathf.Max(0.4f, radius * 10f);
        }
        else if (radius > 0.5f && radius <= 100f)
        {
            return radius * 4f;
        }
        else
        {
            return radius + 400f;
        }
    }

    /// <summary>
    /// Calculates the maximum camera distance based on the object's radius.
    /// </summary>
    /// <param name="radius">Radius of the object being tracked.</param>
    /// <returns>The maximum camera distance.</returns>
    public static float CalculateMaxDistance(float radius)
    {
        float minimumMaxDistance = 2000f;

        if (radius <= 0.5f)
        {
            return Mathf.Max(minimumMaxDistance, radius * 500f);  // Small objects
        }
        else if (radius > 0.5f && radius <= 100f)
        {
            return Mathf.Max(minimumMaxDistance, radius * 100f);  // Medium objects
        }
        else
        {
            return Mathf.Max(minimumMaxDistance, radius + 2000f);  // Large onjects
        }
    }
}
