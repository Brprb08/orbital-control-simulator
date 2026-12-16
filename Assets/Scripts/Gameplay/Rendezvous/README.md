# Rendezvous code map

Runtime code lives in `Assets/Scripts/Gameplay/Rendezvous`; UI controllers live in
`Assets/Scripts/UI/Rendezvous`. Rendezvous proposes and validates plans; maneuver
nodes own their execution. Existing public types and Unity asset GUIDs are preserved.

- `Planning/RendezvousPlanner.cs`: plan ranking and shared scoring constants.
- `Planning/RendezvousPlanner.Contracts.cs`: arrival goals, propulsion snapshots, progress, results, and internal trials.
- `Planning/RendezvousPlanner.Settings.cs`: immutable worker settings and limits.
- `Planning/RendezvousPlanner.ScalarSearch.cs`: public solve entry point and orbit-aligned finite-burn search.
- `Planning/RendezvousPlanner.VectorSearch.cs`: Lambert transfer seeds, vector correction, and constrained routes.
- `Planning/RendezvousPlanner.SearchCommon.cs`: candidate diversity, acceptance, flight validation, and fuel refinement.
- `Planning/RendezvousPlanner.BurnConstruction.cs`: scalar/vector parameters converted to fuel-limited burns on the live flight clock.
- `Planning/RendezvousPlanner.OrbitalMath.cs`: Lambert, Stumpff, orbital bounds, and orbit geometry.
- `Planning/RendezvousPlanner.LinearAlgebra.cs`: pivoted elimination used by numerical correction.
- `RendezvousPlannerSettings.cs`: inspector settings converted to an immutable planner snapshot.
- `RendezvousFlightSchedule.cs`: timing of remaining burns.

Related systems:

- `../Maneuvers/ManeuverNodeManager.cs` and `ManeuverNodeManager.Rendezvous.cs`: node ownership and flight execution.
- `../../UI/Rendezvous/RendezvousPanelUIController.cs`: target selection, telemetry, and encounter marker.
- `../../UI/Rendezvous/RendezvousPlanUIController.cs`: asynchronous planning, proposal review, and scheduling.
- `../../Rendering/Trajectories/Utils/TrajectoryMatchedPredictor.cs`: shared flight/preview integration; kept shared because other systems use it too.

Planner distances and velocities use simulation units (one unit = 10,000 meters),
while arrival tolerances and delta-v use meters and meters per second. The velocity
residual is weighted by 300 seconds so correction can compare position and speed
errors in one distance-based cost. Burn times are quantized to the float clock used
by live flight before fuel, duration, and spacing are checked.
