# Fleet Operations roadmap

## Station keeping

A player should be able to leave a constellation running for days, open Fleet Operations and see which satellites need attention. A healthy fleet should take one glance. The flight HUD stays unchanged.

**Next up is Phase 4, optional automation.** Keep approval manual until the safeguards and long-run checks below pass.

## Phase 1–3 — Manual station keeping implemented

[Overview and live spacing](UI/Flight/FleetSpacing.cs) use the existing Activity grid to show a constellation without changing Fleet filters, checks or inspection. [Preview corrections](UI/Flight/FleetMaintenance.cs) lets the player review individual corrections, a single plane, or several planes in one operation. **Review all planes** combines the selected layouts with ready individual corrections and checks shared station capacity and flight paths before approval. Each plane keeps its own references.

[Approval](Gameplay/Flight/FormationCorrections.Approval.cs) sends the listed recipients through the fleet journal. See the [user guide](../../docs/User-Guide.md#check-constellation-spacing) and [forecast limits](../../docs/Technical.md#station-keeping-previews).

Keep the [approval and delivery tests](Core/Scenarios/Tests/FleetOperationsTests.Approval.cs) and [flight comparisons](Core/Scenarios/Tests/FleetOperationsTests.Corrections.cs) when changing the planner. The journal verifies impulse and saves the position and velocity errors at the second cutoff. The spacing monitor tracks subsequent drift. Later drift leaves the recorded arrival unchanged.

Elliptical layouts support station keeping. The first satellite keeps its selected true anomaly. New fleets use equal travel times between slots. Older saves retain their original slot phases until the user confirms a constellation redesign. Keep coverage for both layouts in the placement, save and flight tests.

## Phase 3.5 — Independent ground delivery implemented

[Onboard maintenance](Gameplay/Flight/OnboardMaintenance.cs) owns each accepted correction until it schedules both burns or records an outcome. Ready recipients can share a clearance check. Each can proceed without another ground pass. Retries, the reference, estimated vectors and the finite fuel limit survive a save.

Keep testing staggered contacts, cancellation in transit, late ignition, changes during the sweep and partial deliveries with drag and J2. Track the last upload step separately from time spent planning and from the accuracy of the flown orbit.

## Phase 4 — Optional automation

Default to **Manual**. **Recommend** prepares a draft for approval. **Automatic** requires explicit opt-in per constellation. Keep reserve, cooldown and spending limits in advanced settings. A manual order takes priority. Pause automatic corrections when the reference changes, a prediction is stale or clearance is uncertain.

Reuse `FleetJournal.Submit` and the existing ground delivery and onboard checks. A pending upload or onboard correction prevents a duplicate. Sandbox keeps direct scheduling. Missions retain their existing rules. Changing mode must never silently cancel or repeat an accepted burn.

**Exit check.** Run 30 simulated days with differential drag, finite fuel, missed passes, an outage and a reload between burns. Compare automatic and manual runs for time outside tolerance, fuel spent, unnecessary corrections and runtime. No duplicate orders or spending below the configured reserve.

## Rules across phases

- Save only durable intent and the minimum timing state needed to resume consistently. Extend [ScenarioData](Core/Scenarios/ScenarioData.cs) and [ScenarioSnapshot](Core/Scenarios/ScenarioSnapshot.cs) as each phase needs them. Rebuild derived views. Older saves open in Manual. Existing schedules and uploads keep their current owners.
- Keep measurement, planning, presentation and permission to execute separate. Extract shared math or validation when two callers need the same rule. Keep UI callbacks out of flight logic.
- Extend [FleetOperationsTests](Core/Scenarios/Tests/FleetOperationsTests.cs) and [ScenarioStoreTests](Core/Scenarios/Tests/ScenarioStoreTests.cs). Check the real flight scene for readability, focus, pause and warp behavior before shipping UI changes.
