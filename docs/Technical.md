# How the simulator runs

A satellite can have three positions at once. There's the one the solver just computed, the one Unity is drawing between physics ticks and the one the maneuver planner thinks it'll reach after a burn. Saving the wrong one would move the spacecraft when you reload.

## Where the state lives

`SimulationBootstrap` builds a `SimContext` for the scene. That's where the systems get hold of one another and pick up settings like J2, drag and whether a command needs a radio link.

One thing that used to get confusing was what happened to a maneuver when you stopped tracking the satellite. Say I schedule a burn on A, switch to B and sit there watching B do absolutely nothing for an hour. A still has to fire on time.

| What I'm looking for | Where it lives |
| --- | --- |
| Which bodies are in the simulation, including Earth | `BodyService` |
| Position, velocity, mass, fuel and the samples used to draw a body between ticks | `NBody` |
| The node I'm dragging around the orbit | `ManeuverNodeManager` |
| An order that's still going up over the radio | `GroundUplinks` |
| The burns the spacecraft is committed to flying | `NBody.Onboard` in `Assets/Scripts/Gameplay/Flight/SpacecraftPlan.cs` |
| Simulation time, step count and pending impacts | `BodyRuntimeCoordinator` |
| Requested warp, speed limits, pause and the hold while editing | `TimeController` |

A draft can have thousands of trajectory samples attached to it so you can drag the marker around. Once the burn is committed the spacecraft needs the ignition time, direction and duration. The editor can let go of the samples. Switching the camera changes which plan the editor shows.

## Inside a physics tick

The base step is 0.02 seconds. Unity's time scale tops out at 100× in the controller. The flight loop uses the requested warp, so at 2,500× we get **50 seconds of flight in one tick**. Above 100, 250 and 500 satellites the warp ceiling drops to 2,000×, 1,000× and 500× respectively.

Say the engine's supposed to come on 12 seconds into that tick and run for five seconds. `BodyPhysicsStepper` has to fit in 12 seconds of coasting, five under thrust and another 33 coasting. An upload finishing partway through can put a brand new burn in the same tick. Changing warp changes how much time we have to get through. An ignition scheduled for T+12 seconds stays at T+12 seconds.

C# packs the bodies into reusable arrays. Position, velocity, engine settings and fuel for a given satellite all use the same index. `NativePhysics` hands those arrays to `Assets/Plugins/Source/Dopri54Physics.cpp`.

The C++ solver takes adaptive Dormand–Prince 5(4) steps in double precision. Two spacecraft covering the same 12 seconds can take different numbers of steps. During a prograde burn the direction of travel changes, so the solver works it out again at each Runge–Kutta stage. With finite fuel the mass drops as the engine runs. A rejected step leaves the starting state and fuel intact. Running out of fuel cuts the engine off.

A collision can happen with the spacecraft clear of each other at **both** ends of a step. First I check how far each body could get under acceleration. For the pairs that could meet, the code reconstructs their relative motion from the endpoint positions and velocities using cubic Hermite interpolation.

<details>
<summary>Rebuilding the native plugin</summary>

The build command is in `Assets/Plugins/Source/SourceAndBuildInfo.md`. Close Unity before replacing `Assets/Plugins/x86_64/PhysicsPlugin.dll` and reopen it to load the new binary. Refreshing the project leaves the old DLL loaded.

</details>

## Forces and coordinates

Earth is the only gravity source in the default simulation. Satellites can hit one another, but they don't pull on one another. J2 and atmospheric drag can be switched on independently. The model leaves out the Moon, the Sun's gravity, higher gravity harmonics and solar radiation pressure.

One Unity distance unit is 10 km. North is +Y. For TLE and GP imports, SGP4 brings all the records to the same UTC instant. Once placed, those satellites fly under the same C++ model as one you put there by hand.

### Why the altitude changes on a circular orbit

Put a satellite in a circular polar orbit with J2 and drag off. Its distance from Earth's center stays the same. Over the poles there's about 21 km more room underneath it than there is over the equator.

The HUD and the atmosphere use height above the WGS84 ellipsoid. Station horizons use the local surface normal. The ground track's circular footprint is an approximation, so check the station itself for a marginal pass. Live contact with Earth and the save validator both account for the flattened poles and the spacecraft's radius.

For an ellipse with semi-major axis `a` and eccentricity `e`, the distances from Earth's center at perigee and apogee are `a(1 − e)` and `a(1 + e)`. To display those two as altitudes I subtract the same equatorial radius every time. Mission altitude targets use that reference too. Otherwise you'd be chasing a moving target trying to circularize a perfectly good orbit.

Drag uses velocity relative to the rotating atmosphere. The solver interpolates log density between 5 km samples through 1,000 km and tapers it to zero at 1,100 km. The acceleration cap is 100 m/s². There's no space weather input.

## Prediction and planning

A line on the screen can come from a few places.

- For a bound two-body orbit, `TrajectoryRenderer` can draw the conic directly.
- A numerical gravity preview can run RK4 on the GPU, including J2.
- For drag-sensitive coasts and finite burns, `TrajectoryMatchedPredictor` and `ManeuverBurnPredictor` call the native flight solver.

The maneuver editor starts each new leg with the position, velocity, mass and fuel predicted at the previous cutoff. `FleetCommand` also works through whatever each recipient already has queued. **Target altitude** solves for the spacecraft you're inspecting and copies the resulting delta-v to the selection. The others can end up at different altitudes. Even the burn durations can be different.

The rendezvous planner starts with analytical transfers for near-circular cases and Lambert arcs for inclined or eccentric transfers. It corrects those estimates for finite burns. For a matched arrival, a 1 m/s velocity error gets the weight of 300 m of position error, the distance you'd drift in five minutes at that speed. **Save fuel** ranks the candidates the search found. There's no guarantee of a global minimum.

Once you start a rendezvous, the maneuver manager checks both spacecraft against the plan on the physics clock, including the coast after the last burn. If the flight diverges too far it cancels the remaining burns. At arrival it checks the actual state against the goal.

## Fleet command execution

In Sandbox a confirmed burn goes straight onto the spacecraft's schedule. In Ground control you can have four uploads pending per spacecraft, with one coming in at a time.

`GroundStations` keeps each site's location, channel count and radio settings together under a stable ID. The map can show you a pass or compare two proposed networks while `GroundUplinks` keeps running the current one. The forecasts take a snapshot of the station rules at a common simulation time.

Each station has 1 to 16 channels. Ongoing transfers get first claim. The scheduler then takes eligible orders by earliest deadline, keeping submission order for ties. It checks contact at both ends of transmission slices up to a second long. Five seconds of data and one of acknowledgement complete the upload. Lose the link four seconds in and you keep those four seconds. Somebody else can use the channel.

For **Ascending node** the spacecraft works out the next eligible crossing from its state when the order is acknowledged. A fixed ignition time can expire while the order is still on the ground.

The delivery forecast looks 90 minutes ahead. Planning a simultaneous burn extends that to 24 hours. Both assume coasting paths and neither reserves a channel. The radio model assumes live telemetry and leaves out antenna pointing, propagation delay and signal strength.

### Station keeping previews

Ten satellites evenly spaced on a circle should be 36° apart. Move all ten ahead by a degree and there's nothing to fix. Move five ahead by a degree and now I've got two groups of five, both of which look perfectly reasonable on their own.

`FormationSpacing` measures progress around an ellipse in orbital time. It subtracts each satellite's assigned phase and looks for a majority that agree on the offset. That common shift cancels out. A split plane goes to review.

Drift has to persist in the same direction for 300 simulated seconds. The threshold is the smaller of 0.5° and a quarter of the nominal slot interval. Once confirmed, a same-direction error has to drop to half the threshold to clear.

**Restore slots** uses a reference orbit and the layout's relative plane and phase offsets. `FormationTransfer` searches a 48-hour window and refines two burns per moving spacecraft. At the second cutoff the predicted position error must be under 100 m and the velocity error under 0.05 m/s. Planning each transfer independently can still leave a close approach on the way there.

For station keeping, `FormationCorrections` checks whether a correction beats coasting at the second cutoff and again one orbit later. It has to help both times. The planner also screens the paths for clearance. In Ground control the upload carries the correction objective. `OnboardMaintenance` can finish planning after contact ends and checks the flight state again before committing.

I keep three readings separate in the activity view. Did the engine deliver the requested delta-v? Did the satellite arrive where it was supposed to? How's the spacing **now**? `FleetJournal` checks each burn against a 1% tolerance clamped to 0.001–0.02 m/s and records the arrival error at cutoff. Later drift doesn't rewrite that result.

## Performance

One of the bigger slowdowns I ran into was a fleet of 50 satellites burning at different times. When one engine fired, the other 49 spacecraft could end up taking the same tiny steps.

When the collision checks rule out contact for the interval, the stepper can put the firing spacecraft in a smaller batch. The others coast across it once. Possible contacts, held impacts and active rendezvous plans keep the shared stepping path.

In a local Unity Editor benchmark, 50 spacecraft each fired anti-normal for 10.123 seconds at their own ascending node. Warp was 2,500× with J2 and drag enabled. I took the slowest physics step during the tracked burn in each of five runs per version. The median of those peaks fell from **24.4 ms to 0.86 ms**. Rendering and UI were outside the timer.

## Validation

These are sample results from a Windows Unity 6000.0.28f1 Edit Mode run. They aren't error bounds for other orbits.

| Flight | Compared with | Result |
| --- | --- | --- |
| Circular orbit, 7,000 km radius, 100 laps | Independent two-body solution, drag and J2 off | 5.48 mm position difference at the end |
| Eccentricity 0.7, 7,000 km perigee radius, 30 laps | Same two-body solution | 7.61 mm at the end |
| GPU coast preview, one-second samples, drag off | Live native flight after 600 s | 5.19 m apart with J2 off, 2.46 m with J2 on |
| 50 staggered anti-normal burns, 2,500×, J2 and drag on | Each predicted cutoff coasted to 6,000 s | All 50 passed the 0.1 m and 0.0001 m/s tolerances |

To run those checks, open **Window → General → Test Runner → EditMode** in Unity. Search for `Accuracy_CircularLEO`, `Accuracy_HighEccentricity`, `GPU_preview_tracks_live_coast` and `StaggeredAntiNormalBurnsMatchEachAscendingNodePreview`. The last one checks agreement with the plan. The timing above came from a separate benchmark. For the same four-burn flight at different warp settings, run `Warp_matches_one_speed_four_burn_flight`.

The long-flight tests solve Kepler's equation by bisection independently of the production propagator. The fleet test compares two paths through the same force model. Neither tells you how closely the sim follows a real satellite.

## Saving and loading

`ScenarioSnapshot` stores live positions and velocities relative to Earth in meters and meters per second. The constellation design is saved separately. A satellite halfway through a transfer has to come back halfway through the transfer, even if its assigned slot is on a completely different orbit.

It also saves attitude, fuel, flight plans, the station network, pending uploads, operation history and workspace settings. On restore the loader builds the bodies and an ID lookup before reconnecting orders to recipients. Even the contact time earned on an interrupted upload comes back. Saves are blocked during thrust and pending removal after an impact.

`ScenarioStore` writes gzip-compressed JSON to a temporary file, flushes it to disk, reads it back, validates the records and checks the spacecraft count before replacing the destination. Manual overwrites keep the last good copy as a `.bak`. If the original is unreadable, an existing backup stays put.

`ScenarioTransition` disables the current scene's roots and loads another copy additively. The original stays in memory until the replacement restores successfully. On failure it reactivates the original, restores the fixed timestep and leaves the clock stopped. Missions keep the sandbox in memory the whole time you're flying them.

<details>
<summary>File compatibility and damaged saves</summary>

The current format is version 2. The reader accepts version 1, rejects unknown versions and can discard invalid orders while keeping independent records. The file and its decompressed contents each have a 16 MiB limit. The reader checks the gzip trailer's checksum and length explicitly because a truncated stream can look like a successful read on Mono. `ScenarioStoreTests` covers damaged files, old saves and interrupted uploads.

</details>

[Back to the README](../README.md)
