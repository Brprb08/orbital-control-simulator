# Physics code map

This folder separates body state/lifecycle, live integration, orbital calculations,
and attitude. The cleanup uses existing scripts; integration helpers stay in the
stepper that owns their buffers. Moved scripts retain their Unity metadata.

- `Bodies/NBody.cs`: mass/fuel configuration, authoritative body state, render interpolation, and prediction requests.
- `Bodies/BodyRuntimeCoordinator.cs`: simulation clock, collision/removal lifecycle, impact holds, and tracking changes.
- `Integration/BodyPhysicsStepper.cs`: batched live physics. Prepares aligned buffers, splits at burn/arrival/contact boundaries, calls native integration, commits fuel and telemetry, and synchronizes bodies.
- `Integration/NativePhysics.cs`: managed declarations and plugin loading; native argument order and marshaling remain unchanged.
- `Orbit/OrbitalCalculations.cs`: state-to-elements conversion and orbital diagnostics.
- `Orbit/KeplerPropagator.cs`: universal-variable two-body coast propagation.
- `Orbit/KeplerUtils.cs`: classical elements to ECI state in SI units.
- `Orbit/PhysicsConstants.cs`: shared unit-scaled constants and atmosphere limits.
- `Attitude/OrbitalFrameUtility.cs` and `OrbitalFrame.cs`: orbital directions with stable fallbacks near degenerate states.
- `Attitude/AttitudeMath.cs`: burn-direction selection.
- `Attitude/AttitudeController.cs`: pointing, slewing, and tracking-driven updates.

The native implementation remains in `Assets/Plugins/Source/Dopri54Physics.cpp`.
Live integration and finite-burn previews share its fuel-aware entry point;
unpowered encounter propagation and existing diagnostic callers also use the other
entry points. Those interfaces remain available.

Simulation distance is in 10 km units, time in seconds, and mass in kilograms.
Thrust is converted before native integration. Position/velocity interpolation
affects display only; physics reads the authoritative state and double simulation
clock. Satellite contact checks use relative cubic motion, conservative bounding
boxes, and earliest-entry roots; removal occurs after the batch finishes.
