# Orbital Control Simulator · Technical README

[← Back to README](../README.md)

[Architecture](#architecture) · [Integration](#integration) · [Forces](#forces) · [Earth and frames](#earth-and-frames) · [Prediction and planning](#prediction-and-planning) · [Performance](#performance) · [Validation](#validation) · [Limitations](#limitations)

## Architecture

The live state, the rendered position and the predicted trajectory have different owners. A preview can be thrown away halfway through editing a burn. The spacecraft has to keep flying.

| Layer | Responsibility |
| --- | --- |
| Unity and C# | Clock, body registry, command timing, contact checks, scenarios and rendering |
| Native C++ | Double-precision propagation, force evaluation, fuel consumption and delivered delta-v |
| GPU compute | RK4 sampling for numerical gravity previews |

`BodyService` owns the body list. On a fixed update, `BodyPhysicsStepper` packs positions, velocities, masses, propulsion and drag inputs into reusable arrays. An index identifies the same satellite across every array. `NativePhysics` passes the batch through `DllImport` to `PhysicsPlugin.dll`. The stepper writes the integrated states back and advances simulation time.

The C++ implementation lives in `Assets/Plugins/Source/Dopri54Physics.cpp`. Rebuild the Windows x86-64 plugin after changing it and restart Unity to load the new binary.

## Integration

The base physics tick is 0.02 s. At 2,500×, a single call has to account for 50 seconds of flight. A five-second maneuver can start and finish comfortably inside that interval.

The managed stepper splits the interval at scheduled burn boundaries. Within each segment the native solver chooses a step independently for each satellite. The seven stages of Dormand–Prince 5(4) produce two estimates. Their difference gives a normalized local error in SI units,

$$
E = \max\left(\frac{\lVert\Delta\mathbf r\rVert}{10^{-4}\,\mathrm m},
\frac{\lVert\Delta\mathbf v\rVert}{10^{-7}\,\mathrm{m/s}}\right).
$$

An oversized trial is retried at a smaller step down to a 2.5 ms floor. Live coast steps are capped at 5 s and powered steps at 0.5 s. The error scales control individual trials. Accumulated phase error still has to be measured over the flight.

**Collision detection** has a separate time-resolution problem. Two satellites can swap sides between samples without ever overlapping at an endpoint. The broad phase bounds possible motion, then the stepper refines candidate encounters using cubic curves built from endpoint positions and velocities. Satellite pairs use relative motion. For Earth contact the polar coordinate of each control point is scaled to transform the ellipsoid into a sphere.

## Forces

The force model combines central gravity, optional J2, atmospheric drag and commanded thrust. Let $R$ be the equatorial radius, $r=\lVert\mathbf r\rVert$ and $q=5(y/r)^2$. In Unity axes, with Y pointing north,

$$
\mathbf a_g=-\frac{\mu}{r^3}\mathbf r+
\frac{3J_2\mu R^2}{2r^5}
\begin{bmatrix}
x(q-1)\\
y(q-3)\\
z(q-1)
\end{bmatrix}.
$$

The unnormalized coefficient is $J_2=0.00108262668$. The latitude dependence comes from $y/r$. Rotating the position around Y leaves that ratio unchanged, which is why the solver needs no longitude lookup.

### Atmospheric drag

The atmosphere co-rotates at $7.2921150\times10^{-5}$ rad/s. With air-relative velocity $\mathbf v_{rel}$, drag and thrust contribute

$$
\mathbf a_D=-\frac{\rho(h)C_D A}{2m}\lVert\mathbf v_{rel}\rVert\mathbf v_{rel},
\qquad \mathbf a_T=\frac{\mathbf F}{m}.
$$

The density lookup uses WGS84 height and 201 rounded values from PDAS Table 1 of the *U.S. Standard Atmosphere 1976*. The knots run from sea level through 1,000 km at 5 km intervals. For fractional position $u$ between adjacent knots,

$$
\rho(h)=\rho_i\exp\left[u\log(\rho_{i+1}/\rho_i)\right].
$$

The plugin precomputes log ratios and indexes the table directly. Densities are converted from kg/m³ to kg/km³ at the native boundary. At 400 km the reference density is approximately $2.803\times10^{-12}$ kg/m³.

Above 1,000 km the last scale height is extrapolated with a cubic taper to zero at 1,100 km. That last 100 km is a numerical extension. Below sea level the lookup clamps to the first sample. Drag acceleration is capped at 100 m/s².

Skipping drag based only on the starting altitude used to miss entries during long ticks. The current filter uses speed and a conservative gravity bound to skip only coasts that cannot reach the atmosphere. Potential crossings retain the native stage checks.

### Propulsion

For finite propellant, $\dot m=-F/(I_{sp}g_0)$. Stage evaluations use the changing mass for thrust and drag. Fuel exhaustion cuts off thrust within the requested window. Unlimited propellant is available for sandbox experiments.

## Earth and frames

One simulation distance unit is 10 km. Equatorial input axes $(X,Y,Z)$ map to Unity $(X,Z,Y)$. Simulation UTC drives sidereal rotation and solar direction when enabled. Sun-synchronous placement uses the requested crossing time to choose the ascending node.

WGS84 geometry stays active with either setting of J2. The equatorial radius is 6,378.137 km and inverse flattening is 298.257223563. Ground stations use geodetic normals. Elevation is measured against the local tangent plane, and the beam test uses the spacecraft-to-station line and geocentric nadir.

The distinction between altitude and orbital radius showed up in an ISS import. Twelve minutes after the test element epoch, subtracting the equatorial radius gave **414.019 km**. Measuring along the WGS84 normal gave **420.958 km** for the same position.

The HUD reports geodetic altitude. Apsis readouts, orbit design inputs and mission objectives subtract the fixed equatorial radius from the radial extrema. This keeps a circular polar orbit circular in the orbital readouts even as its height above the ellipsoid changes.

TLE and GP imports use SGP4 with WGS-72 to initialize all objects at a common UTC. The importer maps the TEME state into the sandbox equatorial frame. From that instant the native flight model takes over.

## Prediction and planning

| Path | Use |
| --- | --- |
| Analytical conic | Eligible bound two-body orbits |
| GPU RK4 | Numerical gravity previews, including J2 |
| Native propagation | Drag-sensitive coasts, finite burns and matched encounter predictions |

The 480 km entry and 520 km exit thresholds govern continuous preview refresh near a dense passage. The hysteresis avoids repeatedly switching modes near the boundary. The physical drag cutoff remains 1,100 km. Ground Track forecasts include enabled perturbations and omit future burns.

Orbital elements are instantaneous two-body fits. For near-circular J2 cases the renderer can sample the predicted coast and refine radial turning points bracketed by sign changes of $\mathbf r\cdot\mathbf v$. These extrema can depart from the 180° separation of a fixed ellipse. The renderer suppresses directions it cannot resolve.

Manual planning supports four queued burns. Each subsequent node starts from the previously predicted post-burn orbit. Rendezvous planning evaluates transfer candidates against the requested arrival geometry, relative velocity and available propulsion. The clock holds during review. Safe rendezvous, offset waypoints and intercepts have different terminal objectives.

## Performance

| Satellites | Maximum warp | Simulated seconds per tick |
| ---: | ---: | ---: |
| 1–100 | 2,500× | 50 |
| 101–250 | 2,000× | 40 |
| 251–500 | 1,000× | 20 |
| 501–1,000 | 500× | 10 |

Fleet distribution mattered more than I expected. These local Windows editor measurements used Unity 6000.0.28f1, 1,000 satellites, a 6,750 km orbital radius, 500× warp, J2 and drag. Each result is the median of 51 physics ticks after two warm-ups.

| Distribution | Median tick |
| --- | ---: |
| Evenly spaced around one inclined ring | 1.49 ms |
| Packed along the same orbit at 2.5 km spacing | 3.53 ms |

The dense case produces more candidate contacts. Both timings exclude rendering and UI.

For station visibility, caching each site's position and sharing results across counts, map lines and analysis reduced a 64,000-pair count pass from **4.47 ms to 2.77 ms**. All decisions matched the uncached loop. The benchmark used 64 stations, 1,000 spacecraft at 7,000 km radius, a 150° beam and 5° minimum elevation. Timings are medians of 21 passes.

## Validation

The most useful comparison depends on the failure you're looking for. Replaying a flight at different speeds tests command timing. An independent secular rate can catch a sign error shared by every replay.

**Four-burn replay.** After 6,000 simulated seconds, the short-burn test measured the following differences between 2,500× and 1×.

| Gravity | Position | Velocity |
| --- | ---: | ---: |
| Central only | 1.033 mm | 1.136 µm/s |
| Central + J2 | 1.045 mm | 1.149 µm/s |

**Nodal drift.** The first-order secular estimate is $\dot\Omega=-\tfrac32 J_2 n(R/p)^2\cos i$, where $p=a(1-e^2)$. Rates below are degrees per day.

| Inclination | Simulated | First order |
| ---: | ---: | ---: |
| 51.6° | −4.478586 | −4.469045 |
| 90° | 0.000000 | 0.000000 |
| 97.87377° | +0.989320 | +0.985626 |

**GPU prediction.** The sampled coast difference at 600 s was 5.19 m with J2 off and 2.46 m with J2 on. Separate full-period J2 cases reached maximum sampled differences of 134 m at zero eccentricity and 167 m at 0.6. These are trajectory-specific measurements.

**Atmosphere.** Standalone checks covered all 201 table knots and 110,000 samples for nonnegative, decreasing density. The Unity entry regression compares one 50-second crossing with 50 one-second steps, with J2 both on and off.

Run **Test Runner → Edit Mode** with graphics enabled. The flight tests in `Assets/Tests/EditMode/GameplayTests` also exercise multi-node and rendezvous plans across all four J2 and drag combinations. The profiling numbers above came from separate local benchmarks.

## Limitations

Earth is the only gravity source. Satellites can collide but exert no mutual gravity. The Sun provides lighting and a time reference. The model omits third-body perturbations, higher harmonics and solar radiation pressure.

The atmosphere has no solar activity or weather inputs. Contact detection doesn't simulate heating or breakup. Footprint and heatmap geometry use circular approximations, while individual station links use the ellipsoid. Long-term agreement with a catalog track depends on the input epoch and the fidelity of the forces.
