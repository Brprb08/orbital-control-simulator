# Orbital Control Simulator · Technical README

[← Back to README](../README.md)

[Architecture](#architecture) · [Integration](#integration) · [Forces](#forces) · [Earth and frames](#earth-and-frames) · [Prediction and planning](#prediction-and-planning) · [Performance](#performance) · [Validation](#validation) · [Limitations](#limitations)

## Architecture

The simulator keeps flight physics, rendering and trajectory previews separate. A preview can be thrown away halfway through editing a burn. The spacecraft will keep moving.

| Layer | Responsibility |
| --- | --- |
| Unity and C# | Clock, body registry, command timing, contact checks, scenarios and rendering |
| Native C++ | Double-precision propagation, force evaluation, fuel consumption and delivered delta-v |
| GPU compute | RK4 sampling for numerical gravity previews |

Unity batches the fleet into one call to the C++ solver and reuses the same arrays each tick.

<details>
<summary>Where to find the flight code</summary>

`BodyService` owns the list of bodies. `BodyPhysicsStepper` packs their data into arrays, calls `NativePhysics` and writes the results back. The same index refers to the same satellite across all arrays.

The C++ implementation lives in `Assets/Plugins/Source/Dopri54Physics.cpp`. Rebuild the Windows x86-64 plugin after changing it and restart Unity to load the new binary.

</details>

## Integration

The base physics tick is 0.02 s. At 2,500×, a single call has to account for 50 seconds of flight. A five-second maneuver can start and finish inside that interval.

If ignition is scheduled for 12 seconds into the tick, the sequence is **12 seconds coasting, 5 seconds firing, 33 seconds coasting**. Fire those same five seconds at the start of the tick and you end up in a different orbit.

Unity splits the tick at ignition and cutoff. The C++ solver then chooses a step size for each satellite. One spacecraft can coast in long steps while another takes much shorter steps as it enters the atmosphere.

**What if two satellites pass through each other between ticks?** They could be kilometers apart at both ends of the tick. The simulator first rules out pairs that couldn't have met. For the remaining pairs, it uses their starting and ending positions and velocities to estimate the paths they took and checks for contact along the way.

<details>
<summary>How the solver picks a step size</summary>

Dormand–Prince 5(4) gives two estimates of the spacecraft's next position and velocity. If they disagree too much, the solver retries with a shorter step before updating the spacecraft or spending any fuel.

During live flight, steps are capped at 5 seconds while coasting and 0.5 seconds under thrust. The solver stops reducing a step at 2.5 milliseconds. Those checks only cover one step, which is why I also compare entire flights at different speeds.

</details>

## Forces

Start with Earth's gravity and you can fly a simple two-body orbit. Turn on **J2** and **atmospheric drag** independently to see what each one changes.

**J2 changes the direction an orbit faces.** Earth bulges at the equator, and the extra pull from that bulge can slowly rotate an inclined orbital plane. It's the effect that makes a Sun-synchronous orbit possible.

So where does latitude come in? Unity's Y axis points north. At the equator, Y is zero. Over the North Pole, Y equals the full distance from Earth's center. The ratio between the two gives the solver the latitude information it needs. Longitude drops out because the bulge is symmetric around the spin axis.

**Drag depends on how fast you're moving through the air.** The atmosphere rotates with Earth. Two satellites at the same altitude and speed can experience different drag if one flies east and the other west.

At high time warp, checking altitude just once per tick used to miss satellites entering the atmosphere. Now the solver skips drag only when it can rule out a crossing during the coast.

**Fuel adds mass.** A lighter spacecraft gets more acceleration from the same engine. The solver updates mass during a burn and cuts the engine if the tank runs dry, even halfway through a tick.

<details>
<summary>Atmosphere data and model limits</summary>

Density comes from 201 samples in PDAS Table 1 of the *U.S. Standard Atmosphere 1976*, spaced every 5 km from sea level to 1,000 km. The solver interpolates the logarithm of density between samples and tapers the result to zero by 1,100 km. That final 100 km is a numerical extension. Drag acceleration is capped at 100 m/s².

</details>

## Earth and frames

**Why did the same ISS import give me both 414 km and 421 km?**

Twelve minutes after the timestamp in the orbit data, I got two answers for the same position. Subtracting Earth's equatorial radius gave me 414.019 km. Measuring height above the WGS84 ellipsoid gave me 420.958 km.

Earth flattens toward the poles. Even in a perfectly circular polar orbit, the ground gets closer and farther away twice per orbit.

- **HUD altitude** measures height above the WGS84 ellipsoid. Ground stations use the same shape to work out their local horizon.
- **Apogee and perigee** use a fixed equatorial radius as the reference. Orbit design and mission targets follow that convention too.

Turning off J2 changes the gravity calculation. Earth keeps its shape either way.

<details>
<summary>Orbit imports, coordinates and time</summary>

TLE and GP imports use SGP4 with WGS-72 to initialize all objects at a common UTC. The importer maps the TEME state into the sandbox equatorial frame. From that instant the native flight model takes over.

One Unity distance unit represents 10 km. Equatorial coordinates (X, Y, Z) become (X, Z, Y) in Unity. Simulation UTC drives Earth's rotation and the Sun's direction when enabled. For Sun-synchronous placement, the requested equator crossing time sets the orientation of the orbital plane.

</details>

## Prediction and planning

Drawing a simple ellipse is cheap. Predicting where a spacecraft will end up after four burns, each starting from the orbit left by the last one, takes more work.

| Path | Use |
| --- | --- |
| Analytical conic | Eligible bound two-body orbits |
| GPU RK4 | Numerical gravity previews, including J2 |
| Native propagation | Drag-sensitive coasts, finite burns and matched encounter predictions |

Two satellites can reach the same point at the same time and still fly right past each other. The rendezvous planner checks relative velocity at arrival along with position, thrust and fuel. The clock holds while you review the plan.

**Why aren't apogee and perigee always opposite each other?** With J2 enabled, a nearly circular orbit can have small variations in radius that a single ellipse doesn't capture. The renderer can follow the predicted path and look for where the spacecraft switches from moving outward to inward, or vice versa. If it can't pin down a direction, it hides that marker.

<details>
<summary>When previews refresh</summary>

Near a low pass, continuous refresh switches on at 480 km and off again at 520 km. Using different thresholds prevents rapid switching near the boundary. Drag still extends to 1,100 km. Ground Track forecasts include the enabled perturbations and omit future burns.

</details>

## Performance

**With 1,000 satellites spread around one orbit, a physics tick took 1.49 ms.** Packing them closer together more than doubled that time. The fleet size stayed the same, but more pairs needed a closer collision check.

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

**Does time warp change where you end up?** I replayed the same four short burns at 1× and 2,500×. After 6,000 simulated seconds, the final positions differed by about a millimeter in both tests.

| Gravity | Position | Velocity |
| --- | ---: | ---: |
| Central only | 1.033 mm | 1.136 µm/s |
| Central + J2 | 1.045 mm | 1.149 µm/s |

That tells me the two runs agree. They could still share the same bug. So for J2, I compared the simulated rotation rate of the orbital plane with an independent first-order prediction.

| Inclination | Simulated (°/day) | First order (°/day) |
| ---: | ---: | ---: |
| 51.6° | −4.478586 | −4.469045 |
| 90° | 0.000000 | 0.000000 |
| 97.87377° | +0.989320 | +0.985626 |

The direction reverses on opposite sides of 90°, and the polar case stays put. A sign error in the gravity code could pass the replay test and fail this one.

**How close is the GPU preview?** In a 10-minute coast test, the preview differed from the reference by 5.19 m with J2 off and 2.46 m with it on. Over a full orbit, separate J2 tests saw peak sampled differences of 134 m for a circular orbit and 167 m at an eccentricity of 0.6. Those numbers depend on the trajectory.

<details>
<summary>Atmosphere checks and running the tests</summary>

Standalone checks covered all 201 density samples and 110,000 evaluations for nonnegative, decreasing density. The Unity regression for atmospheric entry compares one 50-second crossing with 50 one-second steps, with J2 both on and off.

Run **Test Runner → Edit Mode** with graphics enabled. The flight tests in `Assets/Tests/EditMode/GameplayTests` also exercise multi-node and rendezvous plans across all four J2 and drag combinations. The profiling numbers above came from separate local benchmarks.

</details>

## Limitations

Earth is the only gravity source. Satellites can collide but exert no mutual gravity. The Sun provides lighting and a time reference. The model omits third-body perturbations, higher harmonics and solar radiation pressure.

The atmosphere has no solar activity or weather inputs. Contact detection doesn't simulate heating or breakup. Footprint and heatmap geometry use circular approximations, while individual station links use the ellipsoid. Long-term agreement with a catalog track depends on the input epoch and the fidelity of the forces.
