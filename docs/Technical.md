# How the simulator runs

[README](../README.md) · [Gallery](Gallery.md) · [Controls](User-Guide.md)

## Simulation state

Each satellite keeps its own flight plan. When you switch satellites, the editor shows the new plan. The satellite you left still carries out its scheduled burns.

`NBody.OrbitalState` holds position, velocity and accumulated force. `NBody` owns dry mass, fuel, radius and drag settings. Replacing the orbit leaves those settings intact. Flight and prediction use the same total mass. Unity interpolates between physics samples to draw the spacecraft.

[SimulationBootstrap](../Assets/Scripts/Core/Bootstrap/SimulationBootstrap.cs) creates one `SimContext` per flight. Its members are internal to `CoreRuntime` and visible to the test assemblies. Systems that coordinate a flight share the context. Bootstrap passes individual dependencies to controls that need only part of it. For example, the attitude panel observes camera changes through `ICameraTracker`, while the satellite picker uses `CameraController` to change the target.

| State | Component |
| --- | --- |
| Earth and the active spacecraft | `BodyService` |
| Current target and return targets for each camera mode | `CameraTrackingState` in `CameraController` |
| A manual placement waiting for its launch velocity | `PendingVelocityPlacementController.PendingBody` |
| Simulation time, step count and pending impacts | `BodyRuntimeCoordinator` |
| Warp, pause and the temporary hold while planning | `TimeController` |
| Draft burn and the points used to drag it along the orbit | `ManeuverNodeManager` |
| Orders waiting on the ground and the last upload result for each satellite | `GroundUplinks` |
| Scheduled burns in flight order | `NBody.Onboard` in `SpacecraftPlan.cs` |
| How each satellite responded to a fleet command | `SimContext.Journal` (`FleetJournal`) |
| Observation ages, onboard recorders and downlinks | `SurfaceSurvey` |
| Steering from the start of the automatic turn until the engine shuts off | `ScheduledBurn` on the active node |
| Predicted close passes and planned formation arrivals | `ConjunctionMonitor` |

`BodyService.Satellites` lists registered satellites in registration order. A coverage mission copies that list at launch so a lost satellite still counts toward the original objective. `BodyRemoved` lets the camera forget a removed target immediately. At the end of a batch, `MembershipChanged` tells the picker and trajectory renderer to refresh once. The spawner only has to register each new body.

The `OrbitalMath` assembly contains the orbital calculations, units, reference frames and contact geometry. It has no reference to `CoreRuntime`. For calculations that need a live spacecraft, `BodyOrbit` reads the scene state. `TrajectoryInitialState` captures the inputs shared by orbit prediction and rendezvous planning before background work begins.

## Inside a physics tick

Unity’s base physics step is 0.02 seconds. At 2,500×, one tick advances the simulation by 50 seconds. An upload and the entire burn it commands can fit between two rendered frames.

`BodyService` owns one `BodyPhysicsStepper` per flight. Regular ticks, event warp and the flight tests all use that same stepper. It handles orders that a satellite confirms partway through a tick. If a five-second burn starts 12 seconds into a 50-second tick, the stepper splits the tick into three parts.

| Time from start of tick | Motion | Duration |
| --- | --- | --- |
| 0–12 s | Coast | 12 s |
| 12–17 s | Thrust | 5 s |
| 17–50 s | Coast | 33 s |

`FlightBatch` keeps the arrays aligned with fleet membership. `FleetIntegrator` advances the coast and burn intervals. `SweptContacts` checks the paths between samples and reports impacts to `BodyRuntimeCoordinator`.

`NativePhysics` passes reusable arrays of positions, velocities, masses, fuel and engine settings to the C++ solver (`Dopri54Physics.cpp`). Each spacecraft has the same index in every array. The solver uses double precision and adaptive Dormand–Prince 5(4) integration. It can take different numbers of integration steps for different spacecraft over the same interval.

For an aligned prograde burn the solver recalculates thrust direction from velocity at each Runge–Kutta stage. With finite fuel, mass drops during the burn. Rejecting a trial step leaves both the flight state and fuel unchanged. Thrust stops when the fuel runs out.

### Collisions between samples

Two spacecraft can collide between samples. The stepper first estimates the farthest each body could travel under acceleration. For pairs that could meet, it uses cubic Hermite interpolation to reconstruct their relative motion from the positions and velocities at both ends of the step.

Flight previews and the conjunction sweep project the four Bézier control points of each relative arc onto the initial separation direction. If all four projections exceed the contact or warning distance, the whole curve lies beyond that distance in that direction. The remaining candidates get a detailed check.

The coordinator records when each spacecraft was hit. Survey packets sent before the collision can still reach the ground. Event warp stops in the part of the tick where the collision happened. The impact camera and particles keep running after the spacecraft is removed, without pausing the clock.

### Event warp

`CoastStop` stores the event, its absolute time and the spacecraft it depends on. During Warp to, Unity’s clock stays at 1× so extra accelerated ticks don’t run into the countdown. `BodyService.Update` calls `BodyPhysicsStepper.AdvanceEventWarp` to move the whole fleet. The stepper hands control back to Unity between ticks after about 9 ms, or 12 ms for 128 or more satellites. A single tick can take longer.

Each tick covers at most 50 seconds of flight. While commands are uploading or a temporary speed limit applies, the simulator uses the regular slider step. It splits the step at engine, steering, radio and mission events. The clock can pause while the simulator checks for close passes.

The final tick ends at the target time. The ignition option stops ten seconds before engine start. Flight continues at 1× even if the simulation was paused before the warp. Saving during event warp records 1× and loading pauses at the saved time.

The simulator uses the actual flight state to check radio contact, fuel, collisions and mission scores. Warp to an upload result can end partway through a tick when the radio link changes. A mission can also stop a tick at the exact time it checks your score. That keeps the displayed position, clock and score in sync. Near a rendezvous hold the mission checks the pair at least once every 0.25 s and checks that the engine stays off after cutoff.

A new warning, an orbit edit, a change of spacecraft or a speed change can interrupt event warp. A warning can first appear during an ordinary tick. The next event step is capped at the start of the 45-minute warning window.

### Forces and coordinates

In the default simulation only Earth produces gravity. Spacecraft can collide with each other. The model omits mutual gravity between spacecraft, lunar and solar gravity, harmonics above J2 and solar radiation pressure. J2 (Earth’s oblateness) and atmospheric drag can be enabled independently.

One Unity distance unit is 10 km. North is +Y. For TLE and GP imports, SGP4 calculates a starting state at the simulation's UTC time. The native flight model takes over at placement.

Drag uses velocity relative to the rotating atmosphere. The solver interpolates log density between samples spaced 5 km apart up to 1,000 km, then tapers density to zero at 1,100 km. Drag acceleration is capped at 100 m/s². There is no space weather input.

### Altitude and orbital radius

With J2 and drag off, a circular polar orbit has constant radius. The poles are about 21 km closer to Earth’s center than the equator, so the HUD shows about 21 km more altitude over the poles.

- Current altitude and atmospheric density use height above the WGS84 ellipsoid. Surface contact and save validation also account for the spacecraft's radius.
- A station's horizon uses the local surface normal. The circular footprint on Ground Track is approximate.
- Perigee and apogee use a fixed reference. For semi-major axis `a` and eccentricity `e`, the sim subtracts Earth's equatorial radius from `a(1 − e)` and `a(1 + e)`. Mission targets use the same reference.

### Earth and close views

`EarthSurface.shader` combines the day, night, relief and cloud textures. The Sun sets the day–night boundary and relief affects local shading. `AtmosphereShader.shader` draws the far side of the atmospheric shell. The depth buffer hides it behind Earth and foreground objects.

The terrain and sky shaders share the oblate horizon calculation in `EarthLimb.hlsl`. To check continuity at the shell boundary, rotate the camera along the night horizon while varying its altitude from 720 to 820 km. The blue arc should remain continuous.

`EarthCloudDrift` computes both cloud offsets from elapsed simulation time. Tropical and polar clouds drift 3° west per simulated day relative to the ground. Mid-latitude clouds drift 5° east. The shader blends the samples between 22° and 38° and between 52° and 68° in each hemisphere. Pausing, warping and reloading require no extra cloud state in the save. Cloud motion has no effect on drag or survey results.

### Spacecraft close-ups

Satellite Cam uses the displayed model’s dimensions for camera clearance. On selection, `CameraMovement` measures the visible hull and panels around the pivot. The minimum range is at least 1.1 times that radius. During zoom the near plane is capped at half the gap between the camera and the bounding sphere. This keeps the panels clear of the near plane as the spacecraft turns.

`RendezvousView` keeps both satellites in frame. It adjusts the size of the models and the camera’s near plane for the close view, then restores both on exit. The satellites keep their physical radii and positions throughout.

At very short range, rounding two positions in Earth-centred space before subtracting can move a spacecraft several pixels per frame. `CloseUpFrame` subtracts the interpolated focus in double precision. Below 40 km of camera range, the flight camera draws bodies and the environment around this local origin. Markers and vectors project from the same sample. The render callbacks restore the original local transforms and view matrix before the next simulation step. Other cameras, orbit calculations and scenario files keep their usual coordinates.

The `CloseUpKeepsSubpixelAlignmentWhileCrossingFloatBoundaries` tests cover separations of 41 m and 144 m, including a translated camera rig at geostationary altitude. `SatelliteZoomClearsTheWholeModelAndRestoresTheLens` checks hull clearance and near-plane restoration.

For a visual check, use View Target during the last few seconds of braking at 1×. The nozzle, plume and target name should stay aligned. Switch back to Satellite Cam, zoom in and rotate, then switch to Earth Cam. The atmosphere should follow the globe and the orbit lines should return.

## Maneuver planning

The orbit preview uses one of three methods depending on the forces involved.

- `TrajectoryRenderer` can draw a bound two-body orbit directly from its elements.
- A numerical gravity preview can use RK4 on the GPU, including J2.
- For coasts where drag matters and burns that take time to complete, `TrajectoryMatchedPredictor` and `ManeuverBurnPredictor` use the same solver as live flight.

The tracked path ends at Earth or at the earliest predicted satellite collision. `SatelliteContactForecast` checks whether the spacecraft pass within their combined radii at the same time. It searches up to the next burn on either spacecraft. `TrackedOrbitContacts` refreshes the search when both are coasting again. It clips the displayed line and leaves the timed samples used by the maneuver editor intact.

On a nearly circular orbit with J2 enabled, the orbital radius can have several local maxima and minima per revolution. `CoastApsides` brackets these turning points, refines the zeroes of radial velocity and selects the lowest and highest radii. The HUD, burn centering and event warp use those same extrema.

The draft marker shows ignition time. To center a burn on an event, the editor subtracts half the scheduled duration from the event time.

### Attitude and burn execution

`ScheduledBurn` takes over steering 20 seconds before ignition, or earlier if the spacecraft needs longer to turn 180°. The order has to be on board and the previous burn has to finish first. The controller picks a time before ignition and aims where the burn direction will be at that instant. It then tracks the requested direction as it changes. Manual steering is locked from the start of automatic pointing through engine cutoff.

`BurnAxis` stores the thrust direction in double precision. Each prediction has its own copy. During a turn, the solver uses the mean angular progress over intervals limited to 20 ms or 0.25° of rotation, whichever comes first. Once aligned, it resumes orbital steering at each Runge–Kutta stage.

In the simulator’s coordinates, positive normal is `v × r`. Roll has no effect on thrust. The model limits how fast the spacecraft can turn (slew rate). It doesn’t model torque or reaction wheel saturation.

Each burn preview starts with the heading at the end of the previous burn. When the planner knows roughly when an order will arrive, it uses that time in the preview. In flight the controller uses the heading when the order arrives or when automatic pointing starts. Manual thrust follows the spacecraft’s forward axis. Each satellite remembers which pointing mode to return to after a manual lock. Older saves without `resumePointing` default to prograde.

### Queued maneuvers

Each satellite can queue up to four burns. The planner uses the predicted position, velocity, mass and fuel at the end of one burn to preview the next. Once you schedule a burn, the editor can discard the samples it used to position the marker.

`FleetCommand` checks the burns already scheduled for each satellite. Target altitude works out the change in velocity (delta-v) for the satellite you’re inspecting. It gives every selected satellite that same delta-v. If their orbits, masses or engine thrust differ, the burns can take different lengths of time and leave the satellites at different altitudes.

### Rendezvous

Each call to [`RendezvousPlanner.Solve`](../Assets/Scripts/Gameplay/Rendezvous/Planning/RendezvousPlanner.cs) owns its inputs, progress and cancellation token. The search starts with analytical transfers for nearly circular orbits and Lambert arcs for inclined or eccentric orbits. Both searches use the same fuel and timing checks, finite-burn correction loop and final flight validation. The planner gives a 1 m/s velocity error the same weight as a 300 m position error when matching velocities at arrival. Save fuel ranks the transfers the search found. A transfer outside that set may use less fuel.

The maneuver manager checks both satellites against the plan on each physics tick, including the coast after the final burn. If either strays too far, it cancels the remaining burns. At the planned arrival time it measures how far apart the satellites are and how fast they’re moving relative to each other. They may pass even closer later.

For long coasts the preview shows the first and last orbits and every burn. The flight plan still includes the orbits in between.

The encounter timeline in `TrajectoryMatchedPredictor.Timeline.cs` can follow burns of finite duration on both spacecraft. The display stops at the first predicted collision with Earth or each other. The transfer planner can only optimize a flight to a coasting target. It allows time for the first turn, so an order can arrive too late even if the engine hasn’t fired yet.

`RelativeMotion` subtracts positions at the same instant in double precision and projects the result onto the target’s radial, along-track and normal axes. Relative speed is the magnitude of the inertial velocity difference. `RelativeTrace` samples the timeline for display and inserts exact event times. Pass detection uses the underlying timeline.

Once the simulator verifies a safe arrival, it skips warnings for expected passes during the checked 24-hour coast if the pair stays at least as far apart as planned. This applies only to that pair and ends if either satellite burns, the environment changes or the checked coast ends. Predicted impacts always trigger alerts.

## Ground control

In Sandbox, orders go straight onto the satellite’s schedule. In Ground control, you can queue four orders per satellite. Each satellite can receive only one at a time. Several satellites can receive orders at once.

[`FleetOperations`](../Assets/Scripts/UI/Flight/FleetOperations.cs) handles navigation between fleet views. `FleetRoster` keeps selections across filters and pages. Opening a command gives `FleetCommandPanel` a fixed recipient list. `FleetReview` evaluates every recipient, including rows hidden by a filter. `FleetNodeEditor` edits a copy of a proposed burn in 3D. Returning with edits runs the review again for every recipient.

Station keeping already has a separate solution for each spacecraft. Its review retains the exact rows from `FormationCorrections` for approval. The preview and the upload queue use `FleetCommand.UploadDeadline` with the preview time and the actual queue time respectively.

### Sending a burn order

1. Each station has 1–16 radio channels. Uploads already in progress keep their channels. The next free channel goes to the order with the earliest deadline. If deadlines match, the first order in the queue goes first.
2. The station spends five seconds sending the order and the satellite spends one second confirming it. The scheduler checks contact at both ends of each step, at most one second apart. If the link drops, the channel becomes available and the upload keeps its progress.
3. For a timed burn, the station must get confirmation before ignition. For Ascending node, the satellite picks the next usable northbound equator crossing once the order arrives. Flexible orders can wait indefinitely unless you set a deadline. Once the burn is scheduled, the satellite can fire out of radio range.

Ground log shows whether the last order reached each satellite, which station last handled it and why any upload failed. An expired order stays expired when contact returns. Activity shows whether the engine actually fired. A successful upload doesn’t guarantee a successful burn.

### Contact and upload forecasts

`UplinkForecast` replays the queue assuming the spacecraft coast. Forecasts do not reserve channels. Live uploads run on the simulation clock. A station edit or a switch between ground control and sandbox mode refreshes the draft burn preview even when the clock is paused.

Warp to → Ground contact checks the next 24 hours in six-second steps. Once it finds a pass, it narrows the start time down to 0.01 seconds. Warp stops up to 0.1 seconds into the pass. The search can miss a short pass or outage between samples.

| View | Calculation |
| --- | --- |
| Fleet contact strip | `ContactStrip` samples 90 minutes at 30-second intervals. Selecting an out-of-range pending upload adds a search for first contact over 24 hours at six-second intervals. |
| Network setup | `NetworkForecast` compares live and draft station layouts from the same starting state. It samples 24 hours every six seconds. Overlapping passes count once toward each spacecraft's contact time. Very short passes can fall between samples. |
| Test uploads | The test starts with an empty queue and one order per selected spacecraft. It looks for a free channel with a full six-second window ending before the chosen deadline. Live uploads can resume after an interruption. |
| Fleet command review | Flexible burns use a 90-minute delivery estimate. Simultaneous checks the next 24 hours for delivery to every selected satellite. It adds your margin to the last predicted delivery time. |

The radio model assumes live telemetry and leaves out antenna pointing, propagation delay and signal strength.

### Observation and downlink

`SurveyRegion` divides a region spanning 75° of longitude and 35° of latitude into a 16 × 8 grid. Cell centers are evenly spaced in longitude and in the sine of latitude. A horizon check can reject an entire row before the solver evaluates the coverage mask at each center. The visibility model ignores spacecraft attitude, lighting, weather and image resolution.

Every five simulated seconds the sandbox survey interpolates the spacecraft positions at the sample time and converts them to Earth’s rotating frame. Each recorder and the ground archive keep the latest observation time for each cell. An image starts aging when the satellite takes it, even while it’s waiting to be sent.

Every five-second slot starts with a packet of the latest images on board. Recorders in range take turns, and you can give one packet priority. The satellite must be visible at both ends of the slot and the station must stay available throughout. A flight order can take the channel mid-transfer. If the packet fails, the images stay on board.

The ground station processes incoming images before the next observation. All packets have the same size. The simulator doesn’t calculate a radio link budget.

`CoverageSurvey` uses the same grid for missions. The score counts observations per clock hour regardless of radio delivery. In Knock-on Effect, the preview combines observations already made with the remaining samples predicted for the proposed burn. Only observations made during flight count toward the score. Downlink tracking applies to the sandbox survey.

## Station keeping previews

`FormationSpacing` uses time along an elliptical orbit to measure how far around it each satellite has traveled (its phase). It subtracts the phase expected at the satellite’s assigned slot. For each orbital plane, it finds the shortest arc containing more than half of those differences.

If that arc is wider than the drift limit, the planner flags the plane for review. Otherwise it measures drift from the median offset. If the whole plane shifts together, that shared shift cancels out.

The drift limit is 0.5° or a quarter of the angle between slots, whichever is smaller. A satellite has to stay at or beyond the limit in the same direction for 300 simulated seconds before the planner flags it. While it stays on that side, the flag clears once the error drops to half the limit.

Changing a slot in `ConstellationRegistry.Assignments.cs` leaves the satellite’s flight state and recorder alone. Empty slots keep their numbers. You can’t release the last satellite or reassign one with a flight, upload or correction in progress. The spare list estimates phase from a satellite already in the chosen plane. Distance alone can’t tell you how much velocity change a move needs.

### Restoring and correcting slots

Restore slots preserves the layout’s relative plane and phase offsets around a reference orbit. `FormationTransfer` searches a 48-hour window and refines two burns per moving spacecraft. At the second cutoff the predicted position error must be under 100 m and velocity error under 0.05 m/s. Independently planned transfers can still pass close to one another.

`FormationCorrections` compares each correction against the same spacecraft coasting without correction. Spacing must improve both at the second cutoff and one orbit later. The planner also checks the paths for clearance.

In Ground control the station sends the satellite the correction it needs to make. `OnboardMaintenance` can finish planning the burns after the station loses contact. It checks the flight state again before scheduling them.

Activity reports three separate results.

| Field | Measurement |
| --- | --- |
| Burns verified | Delivered delta-v for each burn, with a 1% tolerance clamped to 0.001–0.02 m/s |
| Arrival on target | Position and velocity at the second cutoff. Later drift leaves this result unchanged. |
| Now | Current spacing |

### Atlantic Watch

`AtlanticWatch` starts a sandbox survey with four orbital planes, a separate spare satellite and J2 enabled. It uses the same phase model as station keeping. One satellite starts 10 km above its assigned orbit. To place two unpowered objects, the simulator works backward from their planned close passes. The usual flight, radio and warning systems handle the rest.

## Saving and loading

`ScenarioSnapshot` stores live position and velocity relative to Earth in meters and meters per second. The constellation layout is saved separately. Reloading halfway through a transfer restores the spacecraft on its transfer orbit, even if its assigned slot is somewhere else.

The save includes attitude, starting and remaining fuel, flight plans and workspace settings. `CommunicationsSnapshot` stores station settings, upload progress, ground reports, operation history and maintenance jobs. On load, the simulator looks up each satellite by ID to match it with its orders. You can’t save while an engine is firing or while the simulator is removing a spacecraft after a collision.

Optional version 2 fields store survey observations, the downlink cursor and priority, the relative plot view, the target camera and the last verified safe pair.

The two-satellite camera saves its yaw, pitch, zoom and viewing side separately from Satellite Cam. On load, the camera uses the current separation and available screen space to set the distance. Missing or invalid settings trigger automatic framing. The simulator uses the current radii to check clearance. It never reloads a running forecast job.

`ScenarioStore` writes gzip-compressed JSON to a temporary file, flushes it, reads it back and validates the records and spacecraft count before replacing the destination. Manual overwrites keep the last good copy as a `.bak`. If the original is unreadable, an existing backup stays in place.

When a write starts, `ScenarioChanges` supplies the revision being saved. If another edit arrives before the write completes, the sandbox still has unsaved changes.

`SceneHandoff` keeps the original scene inactive until a replacement finishes loading. If restoration fails, it restores the clock and reactivates only the roots that were active before the switch. `MissionSession` keeps the same sandbox suspended across mission retries.

<details>
<summary>File compatibility and damaged saves</summary>

The current format is version 2. The reader accepts version 1 and rejects unknown versions. It can discard invalid orders while retaining independent records. The compressed file and decompressed contents each have a 16 MiB limit. On Mono, reading a truncated stream can appear to succeed, so the reader checks the checksum and length in the gzip trailer. `ScenarioStoreTests` covers damaged files, older saves and interrupted uploads.

</details>

## Performance

`TimeController` caps Unity’s time scale at 100×. It passes the requested slider speed to the physics step separately. Fleet size determines the maximum slider setting.

| Satellites | Maximum warp |
| --- | --- |
| 1–100 | 2,500× |
| 101–250 | 2,000× |
| 251–500 | 1,000× |
| 501 or more | 500× |

When the bounds on spacecraft motion rule out a collision, the solver can handle satellites under thrust separately. During a rendezvous coast, only the pair being checked needs the smaller time steps. The other satellites can coast through that time in one step. If a collision is possible, the simulator runs the full check.

`ForecastJob<T>` runs one forecast for its caller and discards superseded results. If a close approach search fails, `ConjunctionMonitor` holds event warp until a new search clears the interval.

`ConjunctionSweep` checks for close approaches up to 45 minutes ahead. During event warp it can search farther ahead in one job and defer warnings until they enter that window. For large fleets, up to four workers project independent coasts. The sweep compares all overlapping candidates across the fleet.

The tracked-orbit collision forecast runs separately. It selects the earliest contact across worker results and breaks ties by registration order.

For large fleets the worker reports how far ahead it has ruled out close passes. Before warp can take another step, the search must cover the full warning window beyond the end of that step. If satellites fire at different times, `ConjunctionSweep.CoastWindow.cs` reuses unchanged paths for a limited time. It checks each changed path against the others again. A change to the environment or fleet, or the end of that window, starts a new search.

### Staggered burn benchmark

In a local Unity Editor benchmark, 50 spacecraft each fired anti-normal for 10.123 seconds at their own ascending node. The simulation ran at 2,500× with J2 and drag enabled. Each run recorded the slowest physics step during the tracked burn, excluding rendering and UI. Across five runs per version, the median of these peak times fell from 24.4 ms to 0.86 ms with separate batching.

## Validation

The long-flight tests disable J2 and drag. They compare the native solver’s final position with an independent solution of Kepler’s equation obtained by bisection. The difference measures two-body integration error. Accuracy against real tracking data also depends on the initial conditions and the forces included in the model.

These results came from a Windows Edit Mode run in Unity 6000.0.28f1.

| Test | Comparison | Result |
| --- | --- | --- |
| `Accuracy_CircularLEO` | 7,000 km radius, 100 laps against the independent solution | 5.48 mm final position difference |
| `Accuracy_HighEccentricity` | Eccentricity 0.7, 7,000 km perigee radius, 30 laps against the same solution | 7.61 mm final position difference |
| `GPU_preview_tracks_live_coast` | GPU preview at one-second intervals against native flight after 600 s, drag off | 5.19 m apart with J2 off, 2.46 m with J2 on |
| Staggered burns | 50 anti-normal burns at 2,500× with J2 and drag on, each predicted cutoff coasted to 6,000 s | All 50 met the 0.1 m and 0.0001 m/s tolerances |

Open Window → General → Test Runner in Unity. The EditMode tab runs the tests under `Assets/Tests/EditMode`. Select `PhysicsBatchTests.MeasurePhysicsStep` and `RendezvousPlanner_EditModeTests.SaveFuel_randomized_intercept_benchmark` explicitly to include the performance checks.

The PlayMode tab runs [`SceneHandoffTests`](../Assets/Tests/PlayMode/SceneHandoffTests.cs) in the `OrbitSimulation` scene. The tests exercise placement, tracking and removal, tutorial progress, recovery after failed activation, mission retries and restoring a saved sandbox.

| Test file | Checks |
| --- | --- |
| `EncounterTests.Coasts.cs` | Arrival time, J2 turning points, radio interruptions, attitude changes, collision bounds and worker results |
| `FlightExecution_Accuracy.cs` | `Warp_matches_one_speed_four_burn_flight` compares four burns at different warp settings |
| `FleetOperationsTests.cs` | `StaggeredAntiNormalBurnsMatchEachAscendingNodePreview` compares the planned and flown trajectories under the same force model |
| `EncounterTests.Pointing.cs` | Slew limits and delayed uploads |
| `EncounterTests.CoastWindows.cs` | Warning windows |
| `EncounterTests.RelativeMotion.cs` | Relative flight |
| `EncounterTests.Surveys.cs` | Survey and radio continuity |
| `EncounterTests.Camera.cs` | Camera framing |

## Desktop builds

Save the project in Unity, then run the following command from the project root to build all three archives. On Windows, `Build Desktop.cmd` runs the same build.

```sh
python tools/build_desktop.py
```

Desktop builds require Python 3.10 or later and an activated Unity 6000.0.85f2 editor with Mono build modules for the selected platforms. This editor includes [Unity’s desktop security fix](https://unity.com/security/sept-2025-01/remediation).

The script searches Unity Hub’s default install path and, on Windows, `%LOCALAPPDATA%\Unity\Editors`. Use `--unity` or `UNITY_EDITOR` to specify another editor executable.

The script copies `Assets`, `Packages` and `ProjectSettings` into a temporary project, including uncommitted files saved to disk. Unity can remain open. Package upgrades and platform switches occur in the copy. Only the shader cache in `Builds/DesktopLibrary` carries over between builds.

| Build | Command |
| --- | --- |
| ZIPs named after the current Git tag or commit | `python tools/build_desktop.py` |
| Custom release label | `python tools/build_desktop.py --label v0.2.0` |
| Windows only | `python tools/build_desktop.py --targets windows` |
| Linux and macOS | `python tools/build_desktop.py --targets linux macos` |

The script writes ZIPs and SHA-256 checksums to `Builds/Releases`. Reusing a label replaces that platform’s archive. Labels leave Unity’s product version and save location unchanged. The script does not upload files.

| Target | Open after extraction |
| --- | --- |
| Windows x64 | `OrbitalControlSimulator.exe` |
| Linux x64 | `OrbitalControlSimulator.x86_64` |
| macOS, Intel and Apple silicon | `OrbitalControlSimulator.app` |

Each archive contains the player, its data, the native physics plugin (see `Assets/Plugins/Source/SourceAndBuildInfo.md`) and a short getting-started note. The script checks for `CoreRuntime.dll`, `OrbitalMath.dll`, the scene bootstrap and the platform plugin. On the host platform it also starts the player and checks that a satellite advances in orbit. It then tests the archive.

When the host platform is a build target, the script runs its player in batch mode. This test advances the sandbox by one simulated second and checks for satellite motion. It bypasses the startup save and disables autosaves. Logs are under `Builds`.

Before publishing, test the graphics and controls on each OS. For Mac downloads, [sign and notarize the application](https://developer.apple.com/documentation/security/notarizing-macos-software-before-distribution) with your Apple Developer ID. The build script has no publishing or Developer ID credentials.
