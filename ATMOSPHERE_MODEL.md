# Reference atmosphere

The native integrator uses a fixed **U.S. Standard Atmosphere 1976** density profile. It is not a Jacchia-Roberts implementation and does not model solar activity, geomagnetic storms, latitude, or time-dependent density.

## Data and interpolation

- Source: [PDAS Table 1: U.S. Standard Atmosphere 1976](https://www.pdas.com/bigtables.html), retrieved September 14, 2026. PDAS documents its implementation and the COESA reference at [Atmosphere](https://www.pdas.com/atmos.html). NASA describes the reference model's surface-to-1000-km range at [NESC Atmosphere Models](https://nescacademy.nasa.gov/flightsim/2015/atmosphere).
- 201 geometric-altitude samples, every 5 km from 0 through 1000 km. These are the published rounded table densities, not a full evaluation of the underlying atmosphere equations at each integrator stage.
- Source kg/m³ values are multiplied by 1e9 for the native kg/km³ convention. Existing force/area/velocity conversions remain unchanged.
- Density is interpolated exponentially between adjacent knots. Log ratios are computed once at plugin initialization. Each lookup directly indexes the uniform table and uses one exponential, with no allocation or linear table search.
- All reference values are preserved through 1000 km, including the nonzero 1000-km value. Between 1000 and 1100 km, the last scale height is extrapolated and multiplied by a cubic smooth taper. This is explicitly a numerical extension, not additional standard-atmosphere data. Density reaches zero continuously with zero slope at 1100 km.
- Negative altitudes retain sea-level density as a defensive fallback. This does not substitute for impact termination.

The previous mixed profile and `JR_*` names have been replaced. The new 400-km reference density is approximately 2.803e-12 kg/m³ versus the old 3.725e-12; orbital drag behavior therefore changes as well as gaining coverage above 500 km.

## Physics and prediction

`PhysicsConstants.AtmosphericDragCutoffAltitudeKm` matches the native 1100-km zero-density boundary. `AtmosphereReferenceTopAltitudeKm` describes the separate 1000-km reference limit. Native orbit prediction and accurate maneuver integration use the same density function as live physics.

The existing 480/520-km hysteresis for continuous trajectory refresh is retained as a rendering-work policy, not a physical cutoff. Routine displayed paths outside that band can still use the existing gravity-only approximation. Extending the atmosphere does not make every high-altitude orbit continuously recompute an expensive drag-aware trajectory. Long-horizon preview approximations also remain in place.

The obsolete `NBody.atmosphericDensity0` Inspector control is hidden and no longer gates prediction behavior. It remains serialized for compatibility. It never changed the native fixed density table. Use `dragCoefficient = 0` to disable drag on a body.

## Verification

Standalone validation compared all 201 native knot values with independently parsed source rows, checked 110,000 samples for nonnegative decreasing density, and checked continuity at selected boundaries including 500, 1000, and 1100 km. Runtime and existing test assemblies are compilation-checked; no Unity tests are executed.

Representative native-only benchmarks (1000 bodies, 0.02-second simulation step, median of three 200-step runs):

| Altitude | Previous DLL | New DLL |
|---|---:|---:|
| 100 km | 0.766 ms | 0.809 ms |
| 400 km | 0.428 ms | 0.428 ms |
| 700 km | 0.145 ms | 0.420 ms |
| 1000 km | 0.144 ms | 0.375 ms |
| 1200 km | 0.145 ms | 0.143 ms |

These timings exclude Unity rendering, interop overhead from C#, trajectory jobs, and other gameplay work. The formerly drag-free 500–1100-km region necessarily costs more; table size itself does not introduce a linear lookup cost.

The 100 m/s² acceleration cap and impact-termination improvements remain separate work. This update does not claim to fix them or provide space-weather-driven orbit lifetime predictions.
