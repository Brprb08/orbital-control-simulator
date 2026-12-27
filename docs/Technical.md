# How the simulator runs

[README](../README.md) · [Saving and loading](#saving-and-loading) · [Flight loop](#inside-a-physics-tick) · [Fleet commands](#fleet-command-execution) · [Performance](#performance) · [Validation](#validation)

## Where the state lives

A satellite can have three positions at once. There's the one the solver just computed, the one Unity is drawing between physics ticks and the one the maneuver planner thinks it'll reach after a burn. Saving the wrong one would move the spacecraft when you reload.

[SimulationBootstrap](../Assets/Scripts/Core/Bootstrap/SimulationBootstrap.cs) builds a [SimContext](../Assets/Scripts/Core/Bootstrap/SimContext.cs) for the scene and hands it to the systems during initialization. It holds service references and scenario settings, including the force model and command rules. Each body owns its live orbital state.

| Owner | State |
| --- | --- |
| [BodyService](../Assets/Scripts/Core/Services/BodyService.cs) | Registered bodies, central body and membership changes |
| [NBody](../Assets/Scripts/Physics/Bodies/NBody.cs) | Double-precision position and velocity, mass, propulsion and a persistent scenario ID. Separate samples drive render interpolation. |
| [BodyRuntimeCoordinator](../Assets/Scripts/Physics/Bodies/BodyRuntimeCoordinator.cs) | Elapsed simulation time, step count and pending impacts |
| [TimeController](../Assets/Scripts/Core/Time/TimeController.cs) | Requested warp, population and temporary limits, pause and planning hold |

A planning hold stops the clock while the user edits a draft. Keeping that flag separate from pause means closing the editor can return to the previous speed or leave a paused simulation paused.

## Saving and loading

[ScenarioSnapshot](../Assets/Scripts/Core/Scenarios/ScenarioSnapshot.cs) captures the live positions and velocities relative to Earth, in meters and meters per second. It stores the constellation design separately. A satellite halfway through a transfer has to come back halfway through the transfer, even if its assigned slot is on a completely different orbit.

The snapshot also carries attitude, fuel, flight plans, station settings, the upload outbox, operation history and workspace settings. References use scenario IDs. On restore, the loader builds the bodies and an ID lookup before reconnecting orders to their recipients. Even the contact time earned on an interrupted upload survives. Snapshots are blocked during thrust and pending removal after an impact.

**Writing a file.** [ScenarioStore](../Assets/Scripts/Core/Scenarios/ScenarioStore.cs) writes gzip-compressed JSON to a temporary file, flushes it to disk, reads it back, validates the records and checks the spacecraft count. Only then does it replace the destination. Manual overwrites keep the previous valid file as a `.bak`. If the original has become unreadable, the store preserves an existing backup.

**Replacing a running simulation.** [ScenarioTransition](../Assets/Scripts/Core/Scenarios/ScenarioTransition.cs) disables the active roots of the current scene and loads another instance additively. It unloads the original after the replacement restores successfully. If the replacement fails to initialize or restoration throws, the rollback path reactivates the original roots, restores the fixed timestep and leaves the clock stopped.

[MissionSession](../Assets/Scripts/Gameplay/Missions/MissionSession.cs) uses a similar arrangement. The sandbox stays in memory for the whole mission. Returning to it just reactivates those objects.

<details>
<summary>File compatibility and damaged saves</summary>

[ScenarioData](../Assets/Scripts/Core/Scenarios/ScenarioData.cs) defines the version 2 format. The reader accepts version 1, rejects unknown versions and can discard invalid orders while keeping independent records. The file and its decompressed contents each have a 16 MiB limit. The reader checks the gzip trailer's checksum and length explicitly because a truncated stream can look like a successful read on Mono.

</details>

## Inside a physics tick

The base step is 0.02 s. Unity's time scale is capped at 100× by the controller. The flight loop takes its elapsed time from the requested warp, so at 2,500× it still advances **50 simulated seconds per tick**. Above 100, 250 and 500 satellites the warp ceiling drops to 2,000×, 1,000× and 500× respectively.

Say a five-second burn starts 12 seconds into that tick. [BodyPhysicsStepper](../Assets/Scripts/Physics/Integration/BodyPhysicsStepper.cs) has to account for 12 seconds of coast, five under thrust and another 33 of coast. It also stops at other spacecraft's command boundaries and at upload boundaries. The fleet shares one clock.

C# packs the bodies into reusable arrays with a common index. [NativePhysics](../Assets/Scripts/Physics/Integration/NativePhysics.cs) passes them to the [C++ solver](../Assets/Plugins/Source/Dopri54Physics.cpp). Each spacecraft gets its own adaptive Dormand–Prince 5(4) steps inside that interval. A rejected trial leaves the starting state and fuel intact. With finite propellant the solver updates mass through the burn and cuts thrust at exhaustion. Rebuild the Windows x86-64 DLL and restart Unity after changing the C++ source.

The collision check first bounds how far each body could move under acceleration. For candidate pairs it reconstructs relative motion from both endpoint positions and velocities using cubic Hermite interpolation. A crossing can happen even when both endpoints are clear.

## Forces and coordinates

Earth is the sole gravity source. Spacecraft can collide but exert no gravity on each other. J2 and atmospheric drag can be enabled independently. There are no lunar or solar perturbations, higher gravity harmonics or solar radiation pressure.

- **Frames.** One Unity distance unit is 10 km. North is +Y. TLE and GP imports use SGP4 at the same UTC instant, then hand the state to the native flight model.
- **Altitude.** The HUD, atmospheric density and station horizons use the WGS84 ellipsoid. Apogee, perigee and mission altitude targets use the equatorial radius. On a circular polar orbit the HUD altitude can change while both apsis readings stay constant.
- **Drag.** The solver uses velocity relative to a rotating atmosphere and interpolates log density between 5 km samples through 1,000 km. A numerical taper reaches zero at 1,100 km. Drag acceleration is capped at 100 m/s². There's no space weather input.

## Prediction and planning

[TrajectoryRenderer](../Assets/Scripts/Rendering/Trajectories/TrajectoryRenderer.cs) can draw an eligible bound two-body orbit directly from its conic. Numerical gravity previews can use RK4 on the GPU, including J2. Drag-sensitive coasts and finite burns use native propagation through the [matched predictor](../Assets/Scripts/Rendering/Trajectories/Utils/TrajectoryMatchedPredictor.cs).

[FleetCommand](../Assets/Scripts/Gameplay/Flight/FleetCommand.cs) projects each recipient's remaining queue before adding the proposed maneuver. Each cutoff supplies the next leg's position, velocity, mass and fuel. This is why editing the first burn changes later predictions. The altitude tool solves for one spacecraft and copies the resulting delta-v to the selection. Each recipient still needs its own duration and orbit prediction.

The [rendezvous planner](../Assets/Scripts/Gameplay/Rendezvous/Planning/RendezvousPlanner.cs) starts with analytical transfers for near-circular cases and Lambert arcs for inclined or eccentric transfers. It corrects those estimates with finite burns. For a matched arrival, the solver weights velocity error by the distance it would accumulate in 300 seconds. **Save fuel** ranks the candidates the search found. There's no guarantee of a global minimum.

## Fleet command execution

A confirmed Sandbox burn goes straight onto a schedule. In Ground control, [GroundUplinks](../Assets/Scripts/Gameplay/Flight/GroundUplinks.cs) keeps up to four pending uploads per spacecraft. Each spacecraft can receive one at a time. Stations have 1–16 channels. Ongoing transfers get first claim, then the scheduler considers eligible orders by earliest deadline, preserving submission order for ties.

The scheduler checks contact at both ends of transmission slices up to one second long. Five seconds of data and one of acknowledgement complete an upload. Losing contact releases the channel and preserves progress. Flexible burns recalculate their timing from the state at acknowledgement. A fixed ignition can expire while the order is still waiting.

The delivery forecast looks 90 minutes ahead. Planning a simultaneous burn extends that search to 24 hours. Both assume coasting paths. Neither reserves a future channel. A station outage or another command can change the result. The radio model covers geometry, capacity and upload time. It assumes live telemetry and omits antenna pointing, propagation delay and signal strength.

### Matching orbits and maintaining spacing

[FormationTransfer](../Assets/Scripts/Gameplay/Flight/FormationTransfer.cs) uses the reference spacecraft's orbit and the layout's relative plane and phase offsets. **Restore slots** searches a 48-hour window and refines a pair of finite burns per moving spacecraft. At the second cutoff the predicted position error must be under 100 m and the velocity error under 0.05 m/s. Planning each transfer independently leaves open the possibility of a close approach en route.

[FormationSpacing](../Assets/Scripts/Gameplay/Constellations/FormationSpacing.cs) measures progress around an ellipse in orbital time. It subtracts each member's assigned phase and looks for a tight majority of offsets in the plane. A common shift cancels out. Without a majority the plane goes to review.

Drift must persist in the same direction for 300 simulated seconds. The threshold is the smaller of 0.5° and a quarter of the nominal slot interval. Once confirmed, a same-direction error has to fall to half the threshold to clear. This keeps a reading close to the boundary from switching back and forth.

[Station keeping](../Assets/Scripts/Gameplay/Flight/FormationCorrections.cs) compares a correction with continued coasting at the second cutoff and again one orbit later. A candidate has to improve the spacing at both checks. The planner also [screens the paths for clearance](../Assets/Scripts/Gameplay/Flight/FormationClearance.cs). In Ground control the upload carries a correction objective. [OnboardMaintenance](../Assets/Scripts/Gameplay/Flight/OnboardMaintenance.cs) can plan after contact ends and rechecks the flight state before committing a result.

The [operation journal](../Assets/Scripts/Gameplay/Flight/FleetJournal.cs) checks delivered delta-v against the prediction for each burn. Its tolerance is 1% clamped to 0.001–0.02 m/s. Arrival error is measured at cutoff. Current spacing is sampled separately, so later drift leaves the burn record intact.

## Performance

One of the bigger slowdowns I ran into was a fleet of 50 satellites burning at different times. When one engine fired, the other 49 spacecraft could end up taking the same tiny steps. When the collision checks rule out contact for a whole interval, the stepper puts the firing spacecraft in a smaller batch. The others coast across it once. The native solver updates the local burn direction at each Runge–Kutta stage. Only the firing spacecraft need that work. Possible contacts, held impacts and active rendezvous plans keep the shared stepping path.

In a local Unity Editor benchmark, 50 spacecraft each fired anti-normal for 10.123 seconds at their own ascending node. Warp was 2,500× with J2 and drag enabled. I took the slowest physics step during the tracked burn in each of five runs per version. The median of those peaks fell from **24.4 ms to 0.86 ms**. That measures the physics step alone. Rendering and UI are outside the timer.

## Validation

These comparisons answer different questions. The numbers below are samples from a Windows Unity 6000.0.28f1 Edit Mode run. They aren't error bounds for other orbits.

| Check | Reference | Result |
| --- | --- | --- |
| Circular orbit, 7,000 km radius, 100 laps | Independent two-body solution, drag and J2 off | 5.48 mm position difference at the end |
| Eccentricity 0.7, 7,000 km perigee radius, 30 laps | Same two-body solution | 7.61 mm at the end |
| GPU coast preview, one-second samples, drag off | Live native flight after 600 s | 5.19 m apart with J2 off, 2.46 m with J2 on |
| 50 staggered anti-normal burns, 2,500×, J2 and drag on | Each predicted cutoff coasted to 6,000 s | All 50 passed the 0.1 m and 0.0001 m/s tolerances |

The [long-flight tests](../Assets/Tests/EditMode/GameplayTests/FlightExecution_Accuracy.cs) solve Kepler's equation by bisection independently of the production propagator. The [fleet test](../Assets/Scripts/Core/Scenarios/Tests/FleetOperationsTests.cs) checks agreement between planning and execution under the same force model. The last row gives its pass thresholds. Neither comparison measures how closely the sim follows a real satellite.

[ScenarioStoreTests](../Assets/Scripts/Core/Scenarios/Tests/ScenarioStoreTests.cs) covers damaged files, old saves and interrupted uploads. The [station-keeping tests](../Assets/Scripts/Core/Scenarios/Tests/FleetOperationsTests.Approval.cs) exercise stale plans, partial delivery and cancellation after contact loss.
