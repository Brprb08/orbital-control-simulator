# Reference atmosphere

[Home](README.md) · [Orbital mechanics](docs/Orbital-Mechanics.md) · [Validation](docs/Validation.md)

The [native integrator](Assets/Plugins/Source/Dopri54Physics.cpp) looks up density using height above the WGS84 ellipsoid. At the same height the **U.S. Standard Atmosphere 1976** profile gives the same density at every latitude and time. Solar activity and geomagnetic storms are outside the model.

## Data and interpolation

- Source: [PDAS Table 1: U.S. Standard Atmosphere 1976](https://www.pdas.com/bigtables.html), retrieved September 14, 2026. PDAS documents its implementation and the COESA reference at [Atmosphere](https://www.pdas.com/atmos.html). NASA describes the reference model's surface-to-1000-km range at [NESC Atmosphere Models](https://nescacademy.nasa.gov/flightsim/2015/atmosphere).
- 201 geometric-altitude samples, every 5 km from 0 through 1000 km. These are the published rounded table densities, not a full evaluation of the underlying atmosphere equations at each integrator stage.
- Source kg/m³ values are multiplied by 1e9 for the native kg/km³ convention. Existing force/area/velocity conversions remain unchanged.
- Density is interpolated exponentially between adjacent knots. Log ratios are computed once at plugin initialization. Each lookup directly indexes the uniform table and uses one exponential, with no allocation or linear table search.
- All reference values are preserved through 1000 km, including the nonzero 1000-km value. Between 1000 and 1100 km, the last scale height is extrapolated and multiplied by a cubic smooth taper. This is explicitly a numerical extension, not additional standard-atmosphere data. Density reaches zero continuously with zero slope at 1100 km.
- Negative altitudes retain sea-level density as a defensive fallback. This does not substitute for impact termination.

The previous mixed profile and `JR_*` names have been replaced. The new 400-km reference density is approximately 2.803e-12 kg/m³ versus the old 3.725e-12; orbital drag behavior therefore changes as well as gaining coverage above 500 km.

## Physics and prediction

`PhysicsConstants.AtmosphericDragCutoffAltitudeKm` matches the native 1100-km zero-density boundary. The native table ends at 1,000 km. Native orbit prediction and accurate maneuver integration use the same density function as live physics.

The existing 480/520-km hysteresis for continuous trajectory refresh is retained as a rendering-work policy, not a physical cutoff. Routine displayed paths outside that band can still use the existing gravity-only approximation. Extending the atmosphere does not make every high-altitude orbit continuously recompute an expensive drag-aware trajectory. Long-horizon preview approximations also remain in place.

The obsolete `NBody.atmosphericDensity0` Inspector control is hidden and no longer gates prediction behavior. It remains serialized for compatibility. It never changed the native fixed density table. Use `dragCoefficient = 0` to disable drag on a body.

## Verification

Standalone validation compared all 201 native knot values with independently parsed source rows, checked 110,000 samples for nonnegative decreasing density, and checked continuity at selected boundaries including 500, 1000, and 1100 km. That standalone check predates the [Unity entry regression](Assets/Tests/EditMode/GameplayTests/FlightExecution_Geodesy.cs), which compares a 50-second step crossing the cutoff with 50 one-second steps.

### Historical benchmark

These numbers compare the density profiles at the time the table was introduced. The native-only test used 1,000 bodies, a 0.02-second simulation step and the median of three 200-step runs. For current accelerated flight see [Performance](docs/Performance.md).

| Altitude | Previous DLL | New DLL |
|---|---:|---:|
| 100 km | 0.766 ms | 0.809 ms |
| 400 km | 0.428 ms | 0.428 ms |
| 700 km | 0.145 ms | 0.420 ms |
| 1000 km | 0.144 ms | 0.375 ms |
| 1200 km | 0.145 ms | 0.143 ms |

These timings exclude Unity rendering, interop overhead from C#, trajectory jobs, and other gameplay work. The formerly drag-free 500–1100-km region necessarily costs more; table size itself does not introduce a linear lookup cost.

The solver caps drag acceleration at 100 m/s². The [physics stepper](Assets/Scripts/Physics/Integration/BodyPhysicsStepper.cs) checks for contact with the ellipsoid between tick endpoints. Neither feature models heating or breakup during reentry.
