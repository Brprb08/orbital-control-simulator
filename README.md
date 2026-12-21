# Orbital Control Simulator

This is a real-time orbital mechanics simulator built in Unity, with the actual physics simulation running in native C++.

You can add satellites, change attitude, and apply thrust while the simulation runs, and the orbit updates right away. Real satellite TLEs can be loaded too, or you can place satellites manually or from orbital elements.

Maneuver nodes fire the engine for a set amount of time while gravity keeps acting. You can fly the burns yourself, queue them up, or use the rendezvous planner to meet another satellite.

[Watch the demo video on YouTube](https://youtu.be/w0mEL8PJFN0?si=0LpU4MF2ve1I8Ath)

![Six orbital planes around Earth in the Atlas constellation](./docs/screenshots/atlas-constellation.png)
_The Atlas constellation has 48 satellites in six orbital planes. The selected plane is shown in blue._

---

## Where to Start

- **Open Tutorial** takes you to 19 short lessons across six topics. Start with camera controls or jump straight to a topic like maneuver nodes. You can skip a practice step or minimize the guide and pick up where you left off.
- **Missions** gives you a specific orbit to aim for. Try **A Little Higher** on Easy, then **Round It Out**. The first teaches you to raise apogee. The second teaches you what to do when you get there.
- **Free Cam** lets you create a satellite in the sandbox. For a quick circular orbit, choose **Cartesian** and enter position `700,0,0`, mass `500` and radius `2,2,2`. Click **Place Satellite**, **Circularize**, then **Set Velocity**.

One Cartesian position unit is 10 km. That example starts 7,000 km from Earth's center, about 622 km above the surface. In the Kepler and constellation forms, the equivalent semi-major axis is `7000000` meters.

## Missions

All 18 missions are available from the start. Use the filter to browse by topic.

| Topic | Missions | What you practice |
| --- | ---: | --- |
| Orbital Basics | 6 | Change altitude, period, eccentricity or inclination |
| Multi-burn Maneuvers | 5 | Reshape an orbit with burns at different points |
| Orbital Navigation | 3 | Meet several constraints at once, including altitude and orbital plane |
| Rendezvous Basics | 4 | Time a transfer and match another satellite's velocity manually |

Easy, Normal and Hard change the starting conditions, tolerances and fuel budget. Hints are always available. Retry resets the flight, and orbit review lets you inspect the result with thrust locked. The simulator tracks personal bests for delta-v, time and accuracy by mission and difficulty.

The sandbox pauses while you fly a mission. Return to it to resume where you left off. If you're in Rendezvous Mode, switch back to **Normal Mode** before opening Missions.

## What It Can Do

### Real-Time Orbital Control & Planning
- **Interactive, real-time orbital simulation**
  - Orbits change continuously under gravity, thrust, and drag
  - Manual thrust works at 30x or below. Press **R** to return to 1x
  - Trajectories update immediately, even under time acceleration

- **Free thrust with attitude-based control**
  - Select thrust direction using orbital reference frames
    (prograde, retrograde, radial in/out, normal, anti-normal)
  - Supports both smooth attitude slews and instant reorientation

- **Per-satellite engine and fuel configuration**
  - Configure thrust, specific impulse, dry mass, and fuel mass, with remaining delta-v readouts
  - Sandbox satellites default to unlimited fuel. With finite fuel, mass decreases during a burn and thrust cuts off when the tank runs dry

- **Interactive maneuver node planning**
  - Optional planning built on top of free thrust
  - You can queue up to 4 burns. Each new node gets a full trip around the orbit you should end up in after the previous burn, assuming you still have an orbit.
  - Adjust the timing by dragging the node, using the slider or step buttons, or typing in the time
  - Hold Shift or Ctrl while dragging for finer adjustments. You can also scroll over the node to move it a second at a time, which is pretty handy when one pixel on the slider is several minutes.
  - Burn duration and thrust scale can be tuned with synced sliders and direct-entry fields
  - Burns support prograde, retrograde, radial in/out, and normal/anti-normal directions
  - Burns are simulated as **finite-duration thrust under gravity** (not impulsive delta-v)
  - Preview the new orbit, how much it changes and how long you have until the burn
  - Finalized nodes are pinned and locked to prevent accidental edits
  - Node burns execute automatically when simulation time reaches the planned burn window

- **Satellite rendezvous**
  - Select a target satellite and monitor separation, closing speed, and predicted closest approach
  - Frame both satellites in one camera view and show the target orbit and encounter markers
  - **Safe rendezvous** aims to match motion alongside the target. **Waypoint** lets you specify an offset. **Intercept** aims for contact, which can destroy both satellites.
  - Choose **Save fuel**, **Balanced** or **Start sooner**. With unlimited fuel, **What Budget?** favors fast transfers even when they cost a lot of delta-v.
  - **Build Plan** holds the simulation clock while you review the proposed burns. Check the fuel cost and arrival speed before choosing **Start Plan** or **Cancel Plan**.

### Physics & Numerical Architecture
- **Native C++ orbital integration using a batched Dormand-Prince 5th-order (DoPri5) solver**
  - Designed for numerical stability under long runtimes and high time scales

- **Satellite collision handling**
  - Checks for contact along the simulated flight path, including between step endpoints
  - Both satellites are removed after an impact

- **Trajectory prediction**
  - Simple two-body orbits can be drawn directly from the orbital math, which helps a lot with really large orbits. The actual satellite still gets simulated in C++.
  - GPU-based RK4 integration for numerical orbit previews
  - Extra prediction handling for maneuver previews and cases where drag changes the orbit more noticeably
  - Trajectory prediction runs separately from the main simulation to keep the previews responsive

### Satellite Creation & Configuration
- **Runtime creation and reset of satellites**
  - Cartesian placement using explicit position and velocity vectors
  - Guided manual placement flow with live orbit preview while setting initial velocity
  - One-click launch shaping controls for circularizing, raising apogee, lowering perigee, and changing tilt/radial shape before launch
  - Earth-relative camera support during manual placement to inspect the full orbit path before launch
  - Immediate placement readouts for apogee, perigee, inclination, and eccentricity
  - Real-world TLE loading (Two-Line Element sets) using approximate two-body propagation, not SGP4
  - Keplerian placement from classical orbital elements
  - Configurable multi-plane constellations with satellite selection, member indicators, and orbital-plane visualization
  - Randomized orbits for rapid testing and experimentation

### Orbital Analysis & Visualization
- **Continuous computation of orbital parameters**
  - Apogee, perigee, altitude, velocity, inclination, eccentricity, and orbital period
  - Readouts are used both for live tracked bodies and for placement / maneuver previews
- **Optional vector overlays**
  - Velocity, prograde, radial, and normal reference frames
- **Simplified atmospheric drag modeling**
  - Visible orbital decay for low-altitude orbits

### Time Control & Camera Systems
- **Adjustable simulation speed**
  - Real-time up to 250x time acceleration, with the maximum adjusted based on satellite count
- **Multiple camera modes**
  - Free camera for placement and inspection
  - Target tracking for following a body
  - Earth-relative camera for orbit visualization
  - A pair view for following the controlled satellite and its rendezvous target
  - Camera and UI state handling for placement, velocity setup, and maneuver workflows

---

## Why This Exists

This started because I realized I did not actually understand orbits as well as I thought I did. I was watching a lot of SpaceX launches and seeing the boosters come back and land, but it always made me curious what happens to the payload once it is in space.

I knew the high-level ideas: go fast sideways at a high altitude and you are in an orbit. But I had no real understanding of how maneuvers are performed, how missions like getting to the Moon actually work, how drag is managed, or how satellite constellations are maintained.

This project gave me something I could use to answer those questions. It began as a gray sphere moving around another gray sphere, and changed significantly over time as I learned more about both game development and orbital mechanics.

<details>
<summary><strong>More screenshots</strong></summary>

![Initial velocity controls and a gold orbit preview over Africa](./docs/screenshots/velocity-preview.png)
_The gold line previews a 29° inclined orbit before launch. Adjusting the velocity updates the perigee and apogee on the left._

![Two queued burns with the current orbit in blue and the planned orbit in gold](./docs/screenshots/burn-plan.png)
_A five-second prograde burn raises apogee. A second burn adjusts the orbital plane. The readout shows the predicted orbit after both burns._

</details>

---

## Architecture Overview

The simulation is split between Unity and native code.

All physics integration and force run inside a native C++ DLL. This avoids Unity's single-precision limitations and keeps numerical drift stable, especially when increasing the simulation time scale or applying sustained thrust.

The main simulation step uses a fixed-timestep, batched Dormand-Prince 5th-order (DoPri5) integrator in native C++, with gravity, thrust, and drag evaluated inside the same integration loop. Trajectory previews use separate prediction paths so baseline orbit previews stay responsive while thrust- and drag-sensitive previews can use more appropriate backends.

Unity is responsible for visualization, input handling, UI state, and camera behavior. A big part of the challenge has been keeping placement, camera modes, trajectory previews, and maneuver editing from stepping on each other.

The two layers communicate through a minimal interop boundary using `DllImport`.

<!-- For a deeper breakdown of the physics, interop, validation notes, and limitations, see [TECHNICAL_README.md](./TECHNICAL_README.md). -->

---

## Performance Characteristics

I capped it at 1,000 satellites for now. I tried spawning that many and it was actually pretty smooth at 50x on my machine, which I was not expecting at all. Your mileage may vary.

The more satellites you add, the lower the max time scale gets. At 1,000 satellites it caps out at 75x. Even if you are just watching one satellite coast around Earth, the other 999 are still being simulated.

## Design Constraints and Tradeoffs

This is a single-central-body simulation. All satellites are integrated relative to one body to keep behavior predictable and performance consistent.

The focus is on stability and responsiveness rather than full physical completeness. Some models, such as drag and thrust ramping, are simplified to keep the system interactive in real time.

---

## Testing

The project includes a set of Unity edit-mode tests for areas where mistakes become immediately visible or difficult to debug later.

Run the **Edit Mode** suite in the Unity Test Runner. It covers orbital math, camera behavior, placement, GPU trajectory readback and flight execution. Mission tests fly reference burns through the physics simulation to check that the objectives are reachable.

The goal is not full coverage. The goal is to catch regressions early and keep the core simulation behavior consistent as features are added.

---

## Running the Project

### Requirements

- Unity 6 / 6000.0.28f1 or later
- Windows 64-bit due to native DLL support

### Run in the Unity Editor

1. Clone the repository:
```text
git clone https://github.com/Brprb08/satellite-maneuver-simulation.git
```
2. Open the project in Unity Hub
3. Load
```text
Assets/Scenes/OrbitSimulation.unity
```
4. Press Play

The physics backend is included as a precompiled 64-bit DLL in `Assets/Plugins/x86_64/`, so no separate build step is required.

Supporting runtime libraries such as `libgcc` and `libstdc++` are bundled to avoid dependency issues on systems without a local GCC install.

### Standalone Windows Build

1. Open Build Settings in Unity
2. Select Windows 64-bit as the target platform
3. Ensure the `OrbitSimulation` scene is included
4. Build and run

All required DLLs are included automatically as long as they remain in `Assets/Plugins/x86_64/`.

---

## What This Project Is Not

This is not a full n-body simulator. It does not attempt to model multi-body perturbations or full mission planning.

The focus is on experimentation and understanding orbital behavior.

---

<details>
<summary><strong>Codebase Layout</strong></summary>

```text
OrbitalControlSimulator/
|-- Assets/
|   |-- Scripts/
|   |   |-- Audio/                         // Ambient and feedback audio systems
|   |   |
|   |   |-- Camera/                        // Camera modes, tracking, movement, and zoom rules
|   |   |   |-- Abstractions/              // Camera-facing interfaces and mode enums
|   |   |   |-- Controllers/               // High-level camera coordination
|   |   |   |-- Movement/                  // Camera rig movement and free-camera controls
|   |   |   |-- Tracking/                  // Tracked target/state models
|   |   |   `-- Zoom/                      // Camera distance, clamp, and zoom calculations
|   |   |
|   |   |-- Core/                          // Application core: bootstrapping, time, services, utilities
|   |   |   |-- Bootstrap/                 // Simulation startup, dependency wiring, runtime context
|   |   |   |-- Data/                      // Data helpers, TLE ingestion, and parsing utilities
|   |   |   |   `-- Parsing/
|   |   |   |-- Extensions/                // Shared extension methods
|   |   |   |-- Services/                  // Runtime services
|   |   |   |   `-- Abstractions/
|   |   |   `-- Time/                      // Simulation time scaling and control
|   |   |
|   |   |-- Gameplay/                      // Player-facing simulation features
|   |   |   |-- Constellations/
|   |   |   |-- Flight/                    // Flight control and thrust interaction
|   |   |   |-- Maneuvers/                 // Maneuver nodes, burn math, previews, gizmos, drag handles
|   |   |   |-- Missions/                  // Mission conditions, progress and rendezvous holds
|   |   |   |-- Placement/                 // Satellite spawning and initial-condition tools
|   |   |   |-- Rendezvous/
|   |   |   `-- System/                    // Small gameplay/system helpers
|   |   |
|   |   |-- Physics/                       // Simulation bodies, orbital mechanics, frames, and attitude math
|   |   |   |-- Attitude/                  // Orientation, burn-frame, and attitude helpers
|   |   |   |-- Bodies/                    // Runtime body state and body simulation coordination
|   |   |   |-- Integration/
|   |   |   `-- Orbit/                     // Kepler/orbital calculations, constants, native interop
|   |   |
|   |   |-- Rendering/                     // Trajectory, vector, line, and orbit visualization
|   |   |   |-- Lines/
|   |   |   |-- Maneuvers/
|   |   |   |-- Placement/
|   |   |   |-- Trajectories/
|   |   |   |   |-- Helpers/
|   |   |   |   `-- Utils/
|   |   |   `-- Vectors/                   // Force, velocity, and direction overlays
|   |   |
|   |   |-- Tutorial/                      // Guided tutorial flow and progress state
|   |   |
|   |   `-- UI/                            // UI state, views, controllers, and reusable widgets
|   |       |-- Camera/                    // Camera mode and tracking readout UI
|   |       |-- Components/                // Reusable UI controls and visual widgets
|   |       |   |-- Buttons/
|   |       |   |-- Dialogs/
|   |       |   |-- Drawing/
|   |       |   |-- Dropdowns/
|   |       |   |   `-- SatelliteDropdown/
|   |       |   |-- Indicators/
|   |       |   `-- Utils/
|   |       |-- Core/                      // UI root object, shared references, wiring
|   |       |-- Flight/                    // HUD, orbit preview, and spacecraft attitude UI
|   |       |-- Instructions/
|   |       |-- Maneuvers/                 // Maneuver-node UI controls
|   |       |-- Missions/                  // Mission browser, hints, flight HUD and results
|   |       |-- Placement/                 // Satellite placement UI
|   |       |-- Rendezvous/
|   |       |-- Time/
|   |       |-- Trajectory/                // Trajectory and vector overlay UI
|   |       `-- Tutorial/
|   |
|   |-- Plugins/
|   |   |-- Source/                        // Native C++ physics backend (Dormand-Prince integrator)
|   |   `-- x86_64/                        // Precompiled native physics binaries
|   |
|   `-- Tests/
|       `-- EditMode/
|           |-- CameraTests/
|           |-- GameplayTests/
|           |-- PhysicsTests/
|           |-- PlacementTests/
|           |-- RenderingTests/
|           |-- UITests/
|           `-- UtilsTests/
```
</details>

[Back to Top](#orbital-control-simulator)
