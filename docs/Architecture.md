# How a satellite moves

[Home](../README.md) · [Force model](Orbital-Mechanics.md) · [Performance](Performance.md) · [Tests](Validation.md)

The easiest way to follow the code is to pick one satellite and watch what happens when you press Play. There are three versions of its position worth knowing about. The live state is authoritative, the render position is for drawing, and a prediction is a disposable copy.

## One physics tick

1. [BodyService](../Assets/Scripts/Core/Services/BodyService.cs) owns the registered bodies. Its fixed update gets an interval from [TimeController](../Assets/Scripts/Core/Time/TimeController.cs). At 500× that's ten simulated seconds.
2. [BodyPhysicsStepper](../Assets/Scripts/Physics/Integration/BodyPhysicsStepper.cs) packs positions, velocities, masses, propellant, thrust and drag into reusable arrays. Index *i* must refer to the same satellite in every array. The stepper splits the interval at scheduled burn boundaries and refines possible collisions.
3. [NativePhysics](../Assets/Scripts/Physics/Integration/NativePhysics.cs) crosses the DLL boundary. [Dopri54Physics.cpp](../Assets/Plugins/Source/Dopri54Physics.cpp) advances each satellite relative to Earth in double precision. Mass and acceleration are evaluated at the appropriate stage time during thrust.
4. The stepper writes the accepted states back and accounts for delivered delta-v and fuel. [BodyRuntimeCoordinator](../Assets/Scripts/Physics/Bodies/BodyRuntimeCoordinator.cs) advances simulation time and coordinates removals.

A satellite can cross another satellite's entire diameter between ticks. The contact code uses positions and velocities at both ends to construct cubic curves, then refines plausible intersections. For Earth it stretches the polar coordinate into spherical contact space. Satellite pairs use relative motion.

## What “adaptive” buys us

Dormand–Prince 5(4) uses seven stages to form two estimates of the same step. The difference estimates local error. In the native solver the normalized error is the larger of the position and velocity errors divided by their respective scales.

| Live integration parameter | Value |
| --- | ---: |
| Position error scale | 0.1 mm |
| Velocity error scale | 0.1 µm/s |
| Maximum coast step | 5 s |
| Maximum powered step | 0.5 s |
| Adaptive step floor | 0.0025 s |

An oversized trial can be retried at a smaller step. An easy coast can grow back toward its cap. These are **local controls**. The step floor, accumulated phase error and the fidelity of the forces all matter to a long flight. A 0.1 mm error scale doesn't mean we know where the ISS will be tomorrow to 0.1 mm.

## Which line am I looking at?

| Path | Use |
| --- | --- |
| [Conic sampler](../Assets/Scripts/Rendering/Trajectories/Utils/TrajectoryConicSampler.cs) | A directly sampled ellipse for eligible bound two-body orbits. |
| [GPU RK4](../Assets/Scripts/Rendering/Trajectories/TrajectoryRenderShaderCompute.compute) | Numerical gravity previews, including J2 when enabled. |
| [Matched predictor](../Assets/Scripts/Rendering/Trajectories/Utils/TrajectoryMatchedPredictor.cs) | Propagation for maneuver and encounter calculations that need flight inputs such as thrust and fuel. |
| [CoastPath](../Assets/Scripts/Physics/Orbit/CoastPath.cs) | Unpowered snapshots for sampling future or past positions. Uses the Kepler path when no perturbations apply. |

The [renderer](../Assets/Scripts/Rendering/Trajectories/TrajectoryRenderer.cs) can replace a preview without moving the live satellite. This matters when editing several nodes. A change to the first burn changes the starting point for every subsequent burn.

## Where to make changes

- **Frames and time** — [SimulationSky](../Assets/Scripts/Core/Services/SimulationSky.cs), [FrameUtils](../Assets/Scripts/Core/Data/FrameUtils.cs) and [WGS84](../Assets/Scripts/Physics/Orbit/Wgs84.cs). Cartesian distances are in 10 km units. Equatorial input axes X, Y, Z map to Unity X, Z, Y.
- **Placement** — [GP import](../Assets/Scripts/Core/Data/Parsing/GpImporter.cs) and [spawn data](../Assets/Scripts/Gameplay/Placement/PlacementSpawnBuilder.cs).
- **Flight** — [maneuvers](../Assets/Scripts/Gameplay/Maneuvers/), [rendezvous](../Assets/Scripts/Gameplay/Rendezvous/Planning/) and [mission scoring](../Assets/Scripts/Gameplay/Missions/MissionFlight.cs).
- **Ground operations** — [station geometry](../Assets/Scripts/UI/Flight/GroundTrackCommunications.cs), [map](../Assets/Scripts/UI/Flight/GroundTrackPlot.cs) and [coverage forecasts](../Assets/Scripts/UI/Flight/CoverageAnalysis.cs).
- **Persistence** — [scenario snapshots](../Assets/Scripts/Core/Scenarios/ScenarioSnapshot.cs). Check [compatibility](../Assets/Scripts/Core/Scenarios/README.md) before changing saved fields.

If you change native code, [rebuild the plugin](../Assets/Plugins/Source/SourceAndBuildInfo.md) and restart the editor to load it. Changing the C++ source alone leaves the old solver running.
