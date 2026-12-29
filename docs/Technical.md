# How the simulator runs

[README](../README.md) · [Gallery](Gallery.md) · [User guide](User-Guide.md)

[State](#simulation-state) · [Physics](#inside-a-physics-tick) · [Maneuvers](#maneuver-planning) · [Ground control](#ground-control) · [Station keeping](#station-keeping-previews) · [Saves](#saving-and-loading) · [Validation](#validation)

## Simulation state

Switching cameras halfway through a flight changes which plan the editor shows. The burns stay with the spacecraft. Each [`NBody`](../Assets/Scripts/Physics/Bodies/NBody.cs) holds its own position, velocity, mass and fuel. Unity interpolates between physics samples for display. Maneuver previews work from copies of the flight state.

[`SimulationBootstrap`](../Assets/Scripts/Core/Bootstrap/SimulationBootstrap.cs) builds the scene's `SimContext`. These are the main places to look when following a command through the sim.

| State | Where it lives |
| --- | --- |
| Earth and the active spacecraft | `BodyService` |
| Simulation time, step count and pending impacts | `BodyRuntimeCoordinator` |
| Warp, pause and the temporary hold while planning | [`TimeController`](../Assets/Scripts/Core/Time/TimeController.cs) |
| Draft maneuver and the samples used to drag it along an orbit | [`ManeuverNodeManager`](../Assets/Scripts/Gameplay/Maneuvers/ManeuverNodeManager.cs) |
| Commands still on the ground and the latest upload result per spacecraft | [`GroundUplinks`](../Assets/Scripts/Gameplay/Flight/GroundUplinks.cs) |
| Committed maneuvers, in flight order | [`NBody.Onboard`](../Assets/Scripts/Gameplay/Flight/SpacecraftPlan.cs) |
| Results for each recipient of a fleet command | [`FleetJournal`](../Assets/Scripts/Gameplay/Flight/FleetJournal.cs) |

## Inside a physics tick

The base step is 0.02 seconds. At 2,500× warp that's **50 seconds of flight in one tick**. An order can finish uploading, the engine can fire and the burn can end before Unity draws another frame.

For a five-second burn starting 12 seconds into that tick, [`BodyPhysicsStepper`](../Assets/Scripts/Physics/Integration/BodyPhysicsStepper.cs) splits the flight into 12 seconds of coasting, five under thrust and 33 coasting. C# handles the timing, including new orders acknowledged during the tick.

[`NativePhysics`](../Assets/Scripts/Physics/Integration/NativePhysics.cs) passes reusable arrays of positions, velocities, masses, fuel and engine settings to [the C++ solver](../Assets/Plugins/Source/Dopri54Physics.cpp). A spacecraft keeps the same index across those arrays. The solver uses double precision and adaptive Dormand–Prince 5(4) integration. Two spacecraft can take different numbers of steps over the same interval.

For a prograde burn the solver recalculates thrust direction from velocity at each Runge–Kutta stage. With finite fuel, mass drops during the burn. Rejecting a trial step leaves both the flight state and fuel unchanged. Thrust stops when the fuel runs out.

Two spacecraft can collide between samples even when the endpoints are clear. The stepper first bounds how far each body could travel under acceleration. For pairs that could meet, it reconstructs relative motion from the endpoint positions and velocities using cubic Hermite interpolation.

### Forces and coordinates

Earth is the only source of gravity in the default simulation. Spacecraft can collide with each other. Mutual gravity, lunar and solar gravity, higher harmonics beyond J2 and solar radiation pressure are omitted. J2 and atmospheric drag can be enabled independently.

One Unity distance unit is 10 km. North is +Y. For TLE and GP imports, SGP4 calculates a starting state at the simulation's UTC time. The native flight model takes over at placement.

Drag uses velocity relative to the rotating atmosphere. The solver interpolates log density between samples spaced 5 km apart up to 1,000 km, then tapers density to zero at 1,100 km. Drag acceleration is capped at 100 m/s². There is no space weather input.

### Why altitude changes on a circular orbit

With J2 and drag off, a circular polar orbit stays the same distance from Earth's center. The HUD still shows about 21 km more altitude over the poles than over the equator.

- Current altitude and atmospheric density use height above the WGS84 ellipsoid. Surface contact and save validation also account for the spacecraft's radius.
- A station's horizon uses the local surface normal. The circular footprint on Ground Track is approximate.
- Perigee and apogee use a fixed reference. For semi-major axis `a` and eccentricity `e`, the sim subtracts Earth's equatorial radius from `a(1 − e)` and `a(1 + e)`. Mission targets use the same reference.

## Maneuver planning

The line drawn for an orbit depends on the calculation.

- `TrajectoryRenderer` can draw a bound two-body orbit directly from its elements.
- A numerical gravity preview can use RK4 on the GPU, including J2.
- For drag-sensitive coasts and finite burns, [`TrajectoryMatchedPredictor`](../Assets/Scripts/Rendering/Trajectories/Utils/TrajectoryMatchedPredictor.cs) and [`ManeuverBurnPredictor`](../Assets/Scripts/Gameplay/Maneuvers/Prediction/ManeuverBurnPredictor.cs) use the native flight solver.

The tracked orbit stops at Earth or the first predicted [satellite collision](../Assets/Scripts/Rendering/Trajectories/Utils/SatelliteContactForecast.cs). Crossing orbits only count if both spacecraft get there at the same time, within their combined radii. The check runs up to the next burn on either craft and resumes once both are coasting.

The next node starts from the position, velocity, mass and remaining fuel predicted at the previous cutoff. Once a node is committed, the editor can release the samples used to position it. The onboard queue holds up to four burns.

[`FleetCommand`](../Assets/Scripts/Gameplay/Flight/FleetCommand.cs) works through the existing schedule for each recipient. **Target altitude** solves for the inspected spacecraft and applies that delta-v to the selection. Differences in starting orbit, mass or thrust can give different burn durations and final altitudes.

### Rendezvous

[`RendezvousPlanner`](../Assets/Scripts/Gameplay/Rendezvous/Planning/RendezvousPlanner.cs) starts with analytical transfers for near-circular cases and Lambert arcs for inclined or eccentric transfers. It then corrects for finite burn duration. For a matched arrival, a 1 m/s velocity error carries the same weight as 300 m of position error. **Save fuel** ranks the candidates found during the search. A cheaper transfer may exist outside that set.

During flight the maneuver manager checks both spacecraft against the plan on the physics clock, including the coast after the last burn. Excessive deviation cancels the remaining burns. The arrival check uses the actual separation and relative velocity at the scheduled time. The [closest pass](Gallery.md#rendezvous) can happen later.

## Ground control

In Sandbox, confirmed maneuvers go straight onto the spacecraft's schedule. In Ground control, each spacecraft can have four uploads queued on the ground. Only one can transfer at a time.

### From submission to ignition

1. **Assign a channel.** Each station has 1–16 channels. Ongoing transfers get first claim. The scheduler assigns free channels by earliest deadline, breaking ties by submission order.
2. **Transfer the order.** An upload takes five seconds for data and one for acknowledgement. The scheduler checks contact at both ends of intervals up to one second long. If the link drops, the order keeps its progress and releases the channel.
3. **Schedule the burn.** Fixed-time orders need acknowledgement before ignition. For **Ascending node**, the spacecraft calculates the next eligible crossing at receipt. Flexible orders can wait indefinitely unless given an expiry. Onboard burns can run out of range.

**Ground log** keeps the latest upload result per spacecraft, including the reason for a miss and the last station involved, if any. A new pass can't revive an [expired order](Gallery.md#ground-control). **Activity** tracks execution separately, so an acknowledged order can still show a failed burn.

### Contact and upload forecasts

All of these estimates assume the spacecraft coast. None reserve radio channels.

| View | Calculation |
| --- | --- |
| Fleet contact strip | [`ContactStrip`](../Assets/Scripts/Gameplay/Flight/ContactStrip.cs) samples 90 minutes at 30-second intervals. Selecting an out-of-range pending upload adds a search for first contact over 24 hours at six-second intervals. |
| Network setup | [`NetworkForecast`](../Assets/Scripts/Gameplay/Flight/NetworkForecast.cs) compares live and draft station layouts from the same starting state. It samples 24 hours every six seconds. Overlapping passes count once toward each spacecraft's contact time. Very short passes can fall between samples. |
| Test uploads | The test starts with an empty queue and one order per selected spacecraft. It looks for a free channel with a full six-second window ending before the chosen deadline. Live uploads can resume after an interruption. |
| Fleet command review | Flexible burns use a 90-minute delivery estimate. **Simultaneous** looks up to 24 hours ahead for delivery to all recipients, then adds the chosen margin to the last predicted delivery. |

The radio model assumes live telemetry and leaves out antenna pointing, propagation delay and signal strength.

## Station keeping previews

[`FormationSpacing`](../Assets/Scripts/Gameplay/Constellations/FormationSpacing.cs) uses orbital time to measure phase along an ellipse. It subtracts each satellite's assigned phase and finds the narrowest arc containing a strict majority of the offsets. If that arc exceeds the drift threshold, the plane goes to review. Otherwise the median offset serves as the reference, so a common shift across the plane cancels out.

The threshold is the smaller of 0.5° and a quarter of the slot interval. An error at or above it must persist in one direction for 300 simulated seconds to count as drift. Once flagged, a same-direction error has to fall to half the threshold to clear.

**Restore slots** takes a reference orbit and preserves the layout's relative plane and phase offsets. [`FormationTransfer`](../Assets/Scripts/Gameplay/Flight/FormationTransfer.cs) searches a 48-hour window and refines two burns per moving spacecraft. At the second cutoff the predicted position error must be under 100 m and velocity error under 0.05 m/s. Independent transfers can still pass close to each other in flight.

For station keeping, [`FormationCorrections`](../Assets/Scripts/Gameplay/Flight/FormationCorrections.cs) compares each correction with coasting at the second cutoff and again one orbit later. It must improve the spacing both times. The planner also screens the paths for clearance. In Ground control the upload carries the correction objective. [`OnboardMaintenance`](../Assets/Scripts/Gameplay/Flight/OnboardMaintenance.cs) can finish planning after contact ends and rechecks the flight state before committing.

**Activity** keeps three measurements separate. **Burns verified** checks each burn's delivered delta-v against a 1% tolerance clamped to 0.001–0.02 m/s. **Arrival on target** checks position and velocity at the second cutoff. **Now** shows current spacing. Later drift leaves the arrival result intact.

## Saving and loading

[`ScenarioSnapshot`](../Assets/Scripts/Core/Scenarios/ScenarioSnapshot.cs) stores live position and velocity relative to Earth in meters and meters per second. The constellation layout is saved separately. Reloading halfway through a transfer restores the spacecraft on its transfer orbit, even if its assigned slot is somewhere else.

The snapshot includes attitude, starting and remaining fuel, flight plans and workspace settings. [`CommunicationsSnapshot`](../Assets/Scripts/Core/Scenarios/CommunicationsSnapshot.cs) captures station settings, upload progress, ground reports, operation history and maintenance jobs. Restore builds the spacecraft ID lookup before reconnecting orders to recipients. Saving is blocked during thrust and while an impacted spacecraft awaits removal.

[`ScenarioStore`](../Assets/Scripts/Core/Scenarios/ScenarioStore.cs) writes gzip-compressed JSON to a temporary file, flushes it, reads it back and validates the records and spacecraft count before replacing the destination. Manual overwrites keep the last good copy as a `.bak`. If the original is unreadable, an existing backup stays in place.

[`ScenarioTransition`](../Assets/Scripts/Core/Scenarios/ScenarioTransition.cs) disables the current scene's roots and loads another copy additively. If restoration fails, it reactivates the original scene, restores the fixed timestep and leaves the clock paused. Missions keep the sandbox in memory for the duration of the flight.

<details>
<summary>File compatibility and damaged saves</summary>

The current format is version 2. The reader accepts version 1, rejects unknown versions and can discard invalid orders while keeping independent records. The file and its decompressed contents each have a 16 MiB limit. The reader checks the gzip trailer's checksum and length because a truncated stream can look like a successful read on Mono. [`ScenarioStoreTests`](../Assets/Scripts/Core/Scenarios/Tests/ScenarioStoreTests.cs) covers damaged files, old saves and interrupted uploads.

</details>

## Performance

`TimeController` caps Unity's own time scale at 100× and passes the requested warp into the physics step. The maximum warp depends on fleet size.

| Satellites | Maximum warp |
| --- | --- |
| 1–100 | 2,500× |
| 101–250 | 2,000× |
| 251–500 | 1,000× |
| 501 or more | 500× |

When the collision checks rule out contact for an interval, the stepper can put firing spacecraft in a smaller batch. The rest coast across that interval once. Possible contacts, held impacts and active rendezvous plans keep the shared stepping path.

In a local Unity Editor benchmark, 50 spacecraft each fired anti-normal for 10.123 seconds at their own ascending node. Warp was 2,500× with J2 and drag enabled. The benchmark recorded the slowest physics step during the tracked burn in each of five runs per version. With separate batching, the median of those peaks fell from **24.4 ms to 0.86 ms**. The timer excluded rendering and UI.

## Validation

The long-flight tests turn J2 and drag off and compare the native solver with an independent solution to Kepler's equation by bisection. The difference measures integration error for a two-body orbit. Real satellite tracking also depends on the initial state and the forces included in the model.

These results came from a Windows Edit Mode run in Unity 6000.0.28f1.

| Test | Comparison | Result |
| --- | --- | --- |
| `Accuracy_CircularLEO` | 7,000 km radius, 100 laps against the independent solution | **5.48 mm** final position difference |
| `Accuracy_HighEccentricity` | Eccentricity 0.7, 7,000 km perigee radius, 30 laps against the same solution | 7.61 mm final position difference |
| `GPU_preview_tracks_live_coast` | GPU preview at one-second intervals against native flight after 600 s, drag off | 5.19 m apart with J2 off, 2.46 m with J2 on |
| Staggered burns | 50 anti-normal burns at 2,500× with J2 and drag on, each predicted cutoff coasted to 6,000 s | All 50 met the 0.1 m and 0.0001 m/s tolerances |

Open **Window → General → Test Runner → EditMode** to run the checks. [Flight accuracy tests](../Assets/Tests/EditMode/GameplayTests/FlightExecution_Accuracy.cs) also include `Warp_matches_one_speed_four_burn_flight`, which compares a four-burn flight at different warp settings. The [fleet test](../Assets/Scripts/Core/Scenarios/Tests/FleetOperationsTests.cs), `StaggeredAntiNormalBurnsMatchEachAscendingNodePreview`, checks agreement between the plan and the flown trajectory using the same force model.

## Desktop builds

To build all three ZIPs, save your changes in Unity and run this from the project root. On Windows you can also double-click [Build Desktop.cmd](../Build%20Desktop.cmd).

```sh
python tools/build_desktop.py
```

You'll need Python 3.10 or newer and an activated **Unity 6000.0.85f2** editor with the Mono build modules for the platforms you select. The [build script](../tools/build_desktop.py) looks under Unity Hub's default install path and, on Windows, `%LOCALAPPDATA%\Unity\Editors`. Use `--unity` or `UNITY_EDITOR` to point at a different editor executable. The release editor includes [Unity's desktop security fix](https://unity.com/security/sept-2025-01/remediation).

The script copies the saved Assets, Packages and ProjectSettings into a temporary project. That includes local changes, even files you haven't committed. Unity can stay open. Package upgrades and platform switches happen in the copy. Only the shader cache is reused from `Builds/DesktopLibrary` for the next build.

| What you want | Command |
| --- | --- |
| ZIPs named after the current Git tag or commit | `python tools/build_desktop.py` |
| A release with your own label | `python tools/build_desktop.py --label v0.2.0` |
| A Windows build only | `python tools/build_desktop.py --targets windows` |
| Linux and macOS | `python tools/build_desktop.py --targets linux macos` |

Look in `Builds/Releases` for the ZIPs and SHA-256 checksums. Reusing a label replaces that platform's ZIP. Labels only affect the package, leaving Unity's product version and save location alone. Nothing gets uploaded.

| Target | Open after extraction |
| --- | --- |
| Windows x64 | `OrbitalControlSimulator.exe` |
| Linux x64 | `OrbitalControlSimulator.x86_64` |
| macOS, Intel and Apple silicon | `OrbitalControlSimulator.app` |

Each archive includes the player, its data, the [native physics plugin](../Assets/Plugins/Source/SourceAndBuildInfo.md) and a short getting-started note. The script checks for the game assembly, scene bootstrap and target plugin, tests the archive and runs the host platform's player in batch mode when it's among the selected targets. That test advances the sandbox for a simulated second and checks that a satellite moved. It skips the user's startup save and disables autosaves. Logs are under `Builds`.

Before publishing, test the graphics and controls on each OS. For Mac downloads, [sign and notarize the application](https://developer.apple.com/documentation/security/notarizing-macos-software-before-distribution) with your Apple Developer ID. The build script has no publishing or Developer ID credentials.
