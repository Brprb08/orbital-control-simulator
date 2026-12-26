# Orbital Control Simulator · Technical README

[← Back to README](../README.md)

[Architecture](#architecture) · [Integration](#integration) · [Forces](#forces) · [Earth and frames](#earth-and-frames) · [Prediction and planning](#prediction-and-planning) · [Fleet commands](#fleet-command-execution) · [Performance](#performance) · [Validation](#validation) · [Limitations](#limitations)

## Architecture

I keep the live flight state separate from the trajectory shown in Unity. Editing a maneuver can invalidate the whole preview without changing the spacecraft's position, velocity or fuel.

| Layer | Responsibility |
| --- | --- |
| Unity and C# | Clock, body registry, command timing, contact checks, scenarios and rendering |
| Native C++ | Double-precision propagation, force evaluation, fuel consumption and delivered delta-v |
| GPU compute | RK4 sampling for numerical gravity previews |

Unity passes the fleet to the native solver in batches. I reuse the same arrays across physics ticks so each satellite doesn't need its own call into the DLL.

<details>
<summary>Where to find the flight code</summary>

`BodyService` owns the list of bodies. `BodyPhysicsStepper` packs their data into arrays, calls `NativePhysics` and writes the results back. The same index refers to the same satellite across all arrays.

The C++ implementation lives in `Assets/Plugins/Source/Dopri54Physics.cpp`. Rebuild the Windows x86-64 plugin after changing it and restart Unity to load the new binary.

</details>

## Integration

The base physics tick is 0.02 s. At 2,500×, a single call has to account for 50 seconds of flight. A five-second maneuver can start and finish inside that interval.

I handle burn timing in C#. The flight loop splits the tick at ignition and cutoff, then passes each part to the native solver. A burn scheduled 12 seconds into that tick gets 12 seconds of coasting, 5 seconds under thrust and 33 seconds of coasting afterward.

The C++ solver picks its own step size for each satellite. That keeps a single spacecraft entering the atmosphere from forcing the entire fleet to take smaller steps.

For collisions, I check the path between updates. The simulator filters out pairs that can't come into contact, then uses the start and end positions and velocities to estimate the relative motion of each remaining pair. That catches crossings a position check at the end of the tick would miss.

<details>
<summary>Native solver settings</summary>

The native solver uses adaptive Dormand–Prince 5(4). A rejected step leaves position, velocity and fuel unchanged. In live flight, I cap steps at 5 seconds while coasting and 0.5 seconds under thrust, with a 2.5 ms floor on retries.

</details>

## Forces

J2 and atmospheric drag are independent settings. I use the same four combinations across live flight, trajectory prediction, maneuver planning, rendezvous and Ground Track.

**J2.** The native solver and GPU predictor both calculate the correction directly from the spacecraft's position relative to Earth. Unity's Y axis points north, so both use the Y component divided by the distance from Earth's center. Neither needs a separate latitude or longitude lookup.

**Drag.** I originally skipped drag if a satellite started the tick above the atmosphere. At high time warp that missed entries partway through a tick. The solver now uses speed and a conservative estimate of gravitational acceleration to rule out crossings before skipping the calculation. For possible crossings it samples density along the path and uses velocity relative to the rotating atmosphere.

**Propulsion.** With finite fuel enabled, the solver updates mass throughout the burn and cuts thrust at fuel exhaustion, even if there's time left on the scheduled maneuver.

<details>
<summary>Atmosphere data and model limits</summary>

Density comes from 201 samples in PDAS Table 1 of the *U.S. Standard Atmosphere 1976*, spaced every 5 km from sea level to 1,000 km. The solver interpolates the logarithm of density between samples and tapers the result to zero by 1,100 km. That final 100 km is a numerical extension. Drag acceleration is capped at 100 m/s².

</details>

## Earth and frames

An ISS import is where the altitude discrepancy showed up. Twelve minutes after the data epoch, the sim reported **414.019 km** using Earth's equatorial radius. The same position came out to **420.958 km** above the WGS84 ellipsoid.

I use WGS84 for HUD altitude, atmospheric density and ground station horizons, even with J2 disabled. I kept the fixed equatorial reference for apogee, perigee, orbit inputs and mission targets so a circular polar orbit still reads as circular.

<details>
<summary>Orbit imports, coordinates and time</summary>

TLE and GP imports use SGP4 with WGS-72 to initialize all objects at a common UTC. The importer maps the TEME state into the sandbox equatorial frame. From that instant the native flight model takes over.

One Unity distance unit represents 10 km. Equatorial coordinates (X, Y, Z) become (X, Z, Y) in Unity. Simulation UTC drives Earth's rotation and the Sun's direction when enabled. For Sun-synchronous placement, the requested equator crossing time sets the orientation of the orbital plane.

</details>

## Prediction and planning

The trajectory renderer picks a prediction method based on the forces involved and whether the preview includes a burn.

| Path | Use |
| --- | --- |
| Analytical conic | Eligible bound two-body orbits |
| GPU RK4 | Numerical gravity previews, including J2 |
| Native propagation | Drag-sensitive coasts, finite burns and matched encounter predictions |

The maneuver planner chains up to four burns. Each node starts from the predicted state left by the previous burn. The rendezvous planner evaluates arrival position and relative velocity against the available thrust and fuel, then holds the clock while the plan is under review.

Near-circular orbits with J2 were a problem for the apsis markers. The altitude readouts could show a small difference while the lines still pointed in the wrong directions. In those cases the renderer can search the predicted coast for the actual high and low points in orbital radius. It hides a marker if it can't reliably place it.

<details>
<summary>When previews refresh</summary>

Near a low pass, continuous refresh switches on at 480 km and off again at 520 km. Using different thresholds prevents rapid switching near the boundary. Drag still extends to 1,100 km. Ground Track forecasts include the enabled perturbations and omit future burns.

</details>

## Fleet command execution

A fleet review freezes simulation time. For each recipient, [FleetCommand](../Assets/Scripts/Gameplay/Flight/FleetCommand.cs) starts from the live state, predicts the remaining queue in order and uses each burn’s cutoff position, velocity, mass and fuel as the next starting state. Changing the focused preview leaves live queues untouched. Returning to review checks the batch again.

[FormationTransfer](../Assets/Scripts/Gameplay/Flight/FormationTransfer.cs) uses the inspected spacecraft as the reference for [Restore slots](User-Guide.md#match-a-reference-orbit). The target plane rotates from the reference by the original difference in plane indices times the layout’s RAAN spacing. The difference in slot indices and Walker phase gives a time offset around the reference ellipse. This preserves spacing in mean anomaly, so the angle between neighbors varies along an eccentric orbit.

The planner samples departure times and transfer durations within 48 hours. It uses the rendezvous planner’s Lambert solver to compare direct and multi-revolution arcs, filters by fuel and Earth clearance, then refines two finite thrust vectors. The arrival check requires a predicted position error below 100 m and a velocity error below 0.05 m/s at the second cutoff. The search is bounded and can miss feasible transfers. Each satellite is planned independently, so it does not guarantee separation during the transfer or maintain formation afterward.

In Sandbox, confirmed burns go directly to the flight schedule. In Ground control, [GroundUplinks](../Assets/Scripts/Gameplay/Flight/GroundUplinks.cs) keeps an outbox of up to four uploads per spacecraft. A spacecraft has one radio. A station can have up to 16 channels. Active uploads keep their channels. Among the next eligible orders, earlier deadlines take priority, with submission order breaking ties.

The live scheduler checks visibility at both ends of each transmission slice, at most one simulated second apart. Six seconds of credited contact completes an upload. Flexible orders use the state at acknowledgement to recalculate ignition. The 90-minute delivery forecast uses six-second slots and coasting paths. The simultaneous planner looks ahead up to 24 hours. Neither forecast reserves future capacity.

[BodyPhysicsStepper](../Assets/Scripts/Physics/Integration/BodyPhysicsStepper.cs) splits a shared physics step at command boundaries. The tracked spacecraft and other fleet members finish burns before the next acknowledgement is processed. Tracking another spacecraft transfers ownership of the visible queue without changing ignition times.

[FleetJournal](../Assets/Scripts/Gameplay/Flight/FleetJournal.cs) compares delivered propulsive delta-v against the prediction for each leg. The tolerance is 1% bounded between 0.001 and 0.02 m/s. A verified burn can still leave a spacecraft out of position relative to its neighbors.

## Performance

Fleet spacing had a bigger impact than I expected. At 1,000 satellites, packing the same fleet closer together more than doubled the median physics time. More pairs made it through the initial collision filter.

| Distribution | Median tick |
| --- | ---: |
| Evenly spaced around one inclined ring | 1.49 ms |
| Packed along the same orbit at 2.5 km spacing | 3.53 ms |

These are local Windows editor measurements at 500× with J2 and drag enabled. They exclude rendering and UI.

Ground stations had a different bottleneck. The map, link counts and coverage panel all needed the same visibility checks. Caching station positions and sharing the results cut a 64,000-pair pass from **4.47 ms to 2.77 ms**. Every link decision matched the original loop.

<details>
<summary>Benchmark setup and time warp limits</summary>

The flight benchmark used Unity 6000.0.28f1 and a 6,750 km orbital radius. Each result is the median of 51 ticks after two warm-ups. The visibility benchmark used 64 stations, 1,000 spacecraft at a 7,000 km radius, a 150° beam and 5° minimum elevation. Timings are medians of 21 passes.

The simulator limits time warp as the fleet grows.

| Satellites | Maximum warp | Simulated seconds per tick |
| ---: | ---: | ---: |
| 1–100 | 2,500× | 50 |
| 101–250 | 2,000× | 40 |
| 251–500 | 1,000× | 20 |
| 501–1,000 | 500× | 10 |

</details>

## Validation

**Burn timing.** I replayed the same four short burns at 1× and 2,500×. After 6,000 simulated seconds, the final positions differed by about a millimeter in both tests.

| Gravity | Position | Velocity |
| --- | ---: | ---: |
| Central only | 1.033 mm | 1.136 µm/s |
| Central + J2 | 1.045 mm | 1.149 µm/s |

**Fleet burns.** [FleetOperationsTests](../Assets/Scripts/Core/Scenarios/Tests/FleetOperationsTests.cs) compares the preview with three consecutive burns on 50 finite-fuel satellites in five inclined planes with J2 enabled. The test checks position, apsides, inclination, fuel and delta-v at cutoff. It repeats the plan in a single 1,024-second step and with uneven steps through powered flight. These checks measure consistency between forecast and execution. Both use the same native physics.

Separate cases interrupt an upload during a burn, restore 15 pending orders after a station outage and reload a flight plan between burns. They check that orders execute once and stay in sequence.

**J2 drift.** Both replays use the same gravity code, so I also checked the simulated rotation of the orbital plane against an independent first-order prediction.

| Inclination | Simulated (°/day) | First order (°/day) |
| ---: | ---: | ---: |
| 51.6° | −4.478586 | −4.469045 |
| 90° | 0.000000 | 0.000000 |
| 97.87377° | +0.989320 | +0.985626 |

**GPU prediction.** In a 10-minute coast test, the preview differed from the reference by 5.19 m with J2 off and 2.46 m with it on. Over a full orbit, separate J2 tests saw peak sampled differences of 134 m for a circular orbit and 167 m at an eccentricity of 0.6. Those numbers depend on the trajectory.

<details>
<summary>Atmosphere checks and running the tests</summary>

Standalone checks covered all 201 density samples and 110,000 evaluations for nonnegative, decreasing density. The Unity regression for atmospheric entry compares one 50-second crossing with 50 one-second steps, with J2 both on and off.

Run **Test Runner → Edit Mode** with graphics enabled. The flight tests in `Assets/Tests/EditMode/GameplayTests` also exercise multi-node and rendezvous plans across all four J2 and drag combinations. The profiling numbers above came from separate local benchmarks.

</details>

## Limitations

Earth is the only gravity source. Satellites can collide but exert no mutual gravity. The Sun provides lighting and a time reference. The model omits third-body perturbations, higher harmonics and solar radiation pressure.

Ground Control models access, channel capacity and upload time. It assumes live telemetry and does not model antenna pointing, radio link budgets, propagation delay or satellite relays. The coverage heatmap uses the global mask. Individual links also account for local station settings.

The atmosphere has no solar activity or weather inputs. Contact detection doesn't simulate heating or breakup. Footprint and heatmap geometry use circular approximations, while individual station links use the ellipsoid. Long-term agreement with a catalog track depends on the input epoch and the fidelity of the forces.
