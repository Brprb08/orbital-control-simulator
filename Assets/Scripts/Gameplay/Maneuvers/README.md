# Maneuver code map

Maneuvers own manual node scheduling and the execution of validated rendezvous
plans. Prediction helpers live alongside that gameplay code; world markers and
preview presentation live in Rendering; input and screen-space controls live in UI.

- `ManeuverNodeManager.cs`: component lifecycle, shared references, queues, completion, and cancellation.
- `ManeuverNodeManager.Editing.cs`: manual creation, placement, drag timing, and burn tuning.
- `ManeuverNodeManager.Snapshots.cs`: trajectory sampling for the current orbit and subsequent queued burns.
- `ManeuverNodeManager.Rendezvous.cs`: validated plan scheduling, burn advancement, collision outcomes, and flight-clock validation.
- `ManeuverNode.cs`: node schedule, prediction seed, post-burn state, and visual state.
- `ManeuverNodeTiming.cs`: bound-orbit time wrapping.
- `ManeuverBurnMath.cs`: burn overlap and thrust commands shared with live physics.
- `BurnType.cs`: orbital burn direction choices and UI labels.
- `Prediction/ManeuverBurnPredictor.cs`: synchronous coast/burn integration with the native flight integrator and reusable buffers.
- `Prediction/TrajectorySampler.cs`: interpolated positions and finite-difference velocities from snapshots.

Presentation and interaction:

- `../../Rendering/Maneuvers/ManeuverPreviewController.cs`: preview throttling, coast mode selection, node readouts, and preview rendering.
- `../../Rendering/Maneuvers/ManeuverNodeVisualController.cs`: marker creation and destruction.
- `../../UI/Maneuvers/ManeuverNodeUIController.cs`: control setup, timing conversion, and feedback.
- `../../UI/Maneuvers/ManeuverNodeUIController.NumericControl.cs`: private slider/input/step-button binding.
- `../../UI/Maneuvers/NodeDragHandle.cs`: mouse picking and movement along a trajectory.
- `../../UI/Maneuvers/ManeuverNodeIndicator.cs`: screen-space marker and label.

The manager and UI partial files belong to their existing components, preserving
scene bindings and serialized field names. Moved scripts retain their Unity GUIDs.
`burnTime` and `duration` are the execution schedule in seconds; fixed-step fields
remain as compatibility mirrors. Manual placement rounds up to the base simulation
step. Net velocity change includes gravity, while propulsive delta-v comes from the
native integrator and is converted from simulation units to meters per second.

Rendezvous planning remains in `../Rendezvous/`; execution stays on the maneuver
manager so physics-clock validation and queue/event ordering remain together.
