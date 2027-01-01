using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Spawns satellites on randomized orbits using Kepler elements,
/// driven from simple UI buttons. Honors camera mode and shares
/// central-body parameters via ObjectPlacementManager.
/// </summary>
public class RandomSatelliteSpawner : MonoBehaviour
{
    [Header("References")]
    [SerializeField] private Button randomSatButton;
    [SerializeField] private Button burstButton;

    [Header("Counts")]
    [SerializeField] private int clickCount = 1;
    [SerializeField] private int shiftClickCount = 10;
    [SerializeField] private int ctrlClickCount = 100;
    [SerializeField] private int burstCount = 500;

    [Header("Random Orbit Ranges")]
    [SerializeField] private Vector2 eccentricityRange = new Vector2(0.0f, 0.70f);
    [SerializeField] private Vector2 perigeeAltKmRange = new Vector2(700f, 2000f);
    [SerializeField] private Vector2 apogeeAltKmRange = new Vector2(700f, 35000f);

    [SerializeField] private float minAltDifferenceKm = 50f;
    [SerializeField] private Vector2 massRangeKg = new Vector2(500f, 50_000f);
    [SerializeField] private int maxRetries = 8; // attempts per satellite

    private ObjectPlacementManager placementManager;
    private PlacementUIController placementUI;
    private BodyService bodies;

    internal void Initialize(ObjectPlacementManager placement, PlacementUIController ui, BodyService bodies)
    {
        placementManager = placement;
        placementUI = ui;
        this.bodies = bodies;
    }

    /// <summary>
    /// Hooks button listeners when the spawner becomes active.
    /// </summary>
    private void OnEnable()
    {
        if (randomSatButton != null)
            randomSatButton.onClick.AddListener(OnRandomSatButtonClicked);

        if (burstButton != null)
            burstButton.onClick.AddListener(OnBurstButtonClicked);
    }

    /// <summary>
    /// Unhooks button listeners when the spawner is disabled.
    /// </summary>
    private void OnDisable()
    {
        if (randomSatButton != null)
            randomSatButton.onClick.RemoveListener(OnRandomSatButtonClicked);

        if (burstButton != null)
            burstButton.onClick.RemoveListener(OnBurstButtonClicked);
    }

    /// <summary>
    /// Handles the "Random Sat" button: picks a spawn count based on
    /// modifier keys and spawns a batch of random satellites.
    /// </summary>
    private void OnRandomSatButtonClicked()
    {
        if (placementUI.IsConstellation)
            placementManager.PlaceRandomConstellation();
        else
            SpawnRandomSatellites(GetRandomSpawnCountFromModifiers());
    }

    private void OnBurstButtonClicked() => SpawnRandomSatellites(Mathf.Max(1, burstCount));

    /// <summary>
    /// Maps key modifiers to a spawn count (click, Shift+click, Ctrl/Cmd+click).
    /// </summary>
    private int GetRandomSpawnCountFromModifiers()
    {
        int count = clickCount;

        if (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift))
            count = shiftClickCount;

#if UNITY_EDITOR_OSX || UNITY_STANDALONE_OSX
        bool ctrlOrCmd = Input.GetKey(KeyCode.LeftCommand) || Input.GetKey(KeyCode.RightCommand);
#else
        bool ctrlOrCmd = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);
#endif
        if (ctrlOrCmd)
            count = ctrlClickCount;

        return count;
    }

    /// <summary>
    /// Spawns a batch of random satellites, tracking the last one if any were placed.
    /// </summary>
    private void SpawnRandomSatellites(int count)
    {
        if (!placementManager.CanStartPlacement(out var error))
        {
            placementManager.SetFeedback(error);
            return;
        }

        int available = bodies.RemainingSatelliteSlots;
        int placed = 0;
        NBody last = null;

        bodies.BeginBulkRegistration();
        try
        {
            for (int i = 0; i < Mathf.Min(count, available); i++)
            {
                if (TryPlaceOneRandomSatellite(out var created))
                {
                    placed++;
                    last = created;
                }
            }
        }
        finally
        {
            bodies.EndBulkRegistration();
        }

        if (last != null)
        {
            placementManager.OrbitSpawner.TrackBody(last);
        }

        if (placed == available)
            placementManager.SetFeedback($"Spawned {placed} satellite(s). {bodies.LimitMessage}");
        Debug.Log($"RandomSatelliteSpawner: Spawned {placed}/{count} random satellite(s).");
    }

    /// <summary>
    /// Attempts to generate and place a single random orbit within the configured ranges.
    /// Returns true on success and outputs the created NBody.
    /// </summary>
    private bool TryPlaceOneRandomSatellite(out NBody created)
    {
        created = null;

        var satelliteSpawner = placementManager.OrbitSpawner;
        double mu = placementManager.Mu;
        double earthRadiusMeters = placementManager.EarthRadiusMeters;
        double metersPerUnit = placementManager.MetersPerUnit;

        for (int attempt = 0; attempt < maxRetries; attempt++)
        {
            float mass = UnityEngine.Random.Range(massRangeKg.x, massRangeKg.y);

            float perigeeAltKm = UnityEngine.Random.Range(perigeeAltKmRange.x, perigeeAltKmRange.y);
            float minApogeeAllowedKm = Mathf.Max(perigeeAltKm + minAltDifferenceKm, apogeeAltKmRange.x);
            float maxApogeeAllowedKm = apogeeAltKmRange.y;

            if (minApogeeAllowedKm >= maxApogeeAllowedKm)
                continue; // no valid apogee for this perigee, retry

            float apogeeAltKm = UnityEngine.Random.Range(minApogeeAllowedKm, maxApogeeAllowedKm);

            double perigeeRadiusMeters = earthRadiusMeters + perigeeAltKm * (double)SimulationUnits.MetersPerKilometer;
            double apogeeRadiusMeters = earthRadiusMeters + apogeeAltKm * (double)SimulationUnits.MetersPerKilometer;

            // Ellipse endpoints give a = (rp + ra)/2 and e = (ra - rp)/(ra + rp).
            double semiMajorAxisMeters = 0.5 * (perigeeRadiusMeters + apogeeRadiusMeters);
            double eccentricity = (apogeeRadiusMeters - perigeeRadiusMeters) / (apogeeRadiusMeters + perigeeRadiusMeters);

            eccentricity = Mathf.Clamp((float)eccentricity, eccentricityRange.x, eccentricityRange.y);

            float inclinationDeg = UnityEngine.Random.Range(0f, 180f);
            float raanDeg = UnityEngine.Random.Range(0f, 360f);
            float argumentOfPerigeeDeg = UnityEngine.Random.Range(0f, 360f);
            float trueAnomalyDeg = UnityEngine.Random.Range(0f, 360f);

            try
            {
                var (positionEci, velocityEci) = KeplerUtils.FromElements(
                    semiMajorAxisMeters, eccentricity, inclinationDeg, raanDeg,
                    argumentOfPerigeeDeg, trueAnomalyDeg, mu);

                if (positionEci.magnitude <= earthRadiusMeters * SimulationLimits.OrbitClearanceRadiusMultiplier)
                    continue;

                var pos = FrameUtils.EciToSimulation(positionEci, metersPerUnit);
                var vel = FrameUtils.EciToSimulation(velocityEci, metersPerUnit);

                string name = $"Rand Sat {satelliteSpawner.NextSatelliteIndex}";
                if (name.Length > 15)
                    name = name.Substring(0, 15);

                var spawn = new PlacementSpawnBuilder.SpawnData(name, mass, pos, vel);
                if (!PlacementSafety.TryValidateGeneratedOrbit(spawn, mu, earthRadiusMeters, metersPerUnit, out _))
                    continue;
                created = satelliteSpawner.SpawnOrbit(spawn, trackAfterSpawn: false);
                return created != null;
            }
            catch
            {
                // retry with new random draw
            }
        }

        return false;
    }
}
