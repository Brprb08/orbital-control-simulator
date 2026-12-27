# Maneuver code map

Start with `ManeuverNodeManager` for the draft on screen and `NBody.Onboard` for
what will actually fly. Changing the tracked satellite changes which queue you
see. It doesn't move the commands or stop a burn.

- `ManeuverNodeManager.cs`: the draft, selected flight plan and its completion callbacks.
- `../Flight/SpacecraftPlan.cs`: each spacecraft's committed queue, scheduling, cancellation and command history. Committing a draft releases its drag samples.
- `../Flight/GroundUplinks.cs`: orders waiting for contact or acknowledgement in Ground control.
- `../../Physics/Integration/BodyPhysicsStepper.cs`: advances the fleet through command boundaries and applies thrust, including on untracked spacecraft.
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

The planner in `../Rendezvous/` produces a candidate transfer. The manager puts
the accepted burns on the spacecraft's queue and checks the flight against both
spacecraft's live states through arrival, including any coast after the last burn.
