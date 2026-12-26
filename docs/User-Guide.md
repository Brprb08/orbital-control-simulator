# Sandbox guide

[← Back to README](../README.md) · [First flight](#first-flight) · [Fleet commands](#command-a-constellation) · [Ground control](#send-commands-through-ground-stations) · [Saves](#keep-an-experiment)

## First flight

Choose **Free Cam → Cartesian**. Use these values for a first pass.

| Field | Enter | What it means |
| --- | --- | --- |
| Position | `700,0,0` | 7,000 km from Earth's center |
| Mass | `500` | 500 kg |
| Radius | `2,2,2` | 2 m on each axis |

Click **Place Satellite → Circularize → Set Velocity**. You should see roughly **622 km** of altitude and **7,546 m/s** of speed. A lap takes about **97 minutes** of simulation time.

A heads-up on units. One Cartesian position unit is 10 km. In the Kepler and constellation forms, the same orbit takes a semi-major axis of **7,000,000 meters**. If you typed 622 into either form, you're going to have a bad time.

### Raise the orbit

1. Press **R** to return to 1×. Open the attitude controls and point prograde, along the direction of travel.
2. Apply a short burst of thrust. Watch **apogee**. Most of the change shows up on the other side of the orbit.
3. Stop thrusting, speed up and coast toward apogee. Switch to **Data / Detailed** for the countdown. Slow down again before you get there.
4. Burn prograde near apogee. Now watch **perigee** come up. Stop as the two readings approach each other.

It's pretty easy to go right past circular and end up with a new apogee on the opposite side. That's a good reason to try the same thing with a maneuver node.

## Put a satellite in the sandbox

Start in **Free Cam**. The placement button cycles through the different ways to build an orbit.

| If you have… | Choose | Watch out for |
| --- | --- | --- |
| A point in space and a velocity | Cartesian | Position uses 10 km units. Preview the orbit before setting velocity. |
| An orbit in mind | Kepler | Semi-major axis is in meters from Earth's center. Angles are in degrees. |
| A catalog entry | TLE / GP | Check the epoch and the simulation clock. |
| A whole network | Constellation | Multiply planes by members per plane before placing it. |

**Place Random Satellite** is a quick way to get something flying. On the constellation page the same button becomes **Place Random Constellation**. For a repeatable test, try six planes with eight satellites each, 55° inclination, a 360° RAAN spread and a semi-major axis of 8,378,137 m. Try changing Walker phasing while leaving the plane count alone. Look at the spacing where the planes cross.

Use **Find satellite** for a big fleet. **Earth Cam** makes the orbital planes easier to compare. **Edit Orbit** lets you compare the current and proposed ground tracks before applying a change. Editing an orbit directly bypasses the problem of getting there on the fuel you have.

## Bring in a real orbit

Choose **Paste TLE / GP**. Paste a two-line element set, a named TLE, CelesTrak GP CSV with or without the standard header, or a GP JSON object or array. Review the list, supply dry mass and optional fuel for each spacecraft, then place the batch.

Here's a fixed ISS example from the tests. The epoch is part of the example, so this won't tell you where the station is right now.

```csv
OBJECT_NAME,OBJECT_ID,EPOCH,MEAN_MOTION,ECCENTRICITY,INCLINATION,RA_OF_ASC_NODE,ARG_OF_PERICENTER,MEAN_ANOMALY,EPHEMERIS_TYPE,CLASSIFICATION_TYPE,NORAD_CAT_ID,ELEMENT_SET_NO,REV_AT_EPOCH,BSTAR,MEAN_MOTION_DOT,MEAN_MOTION_DDOT
ISS (ZARYA),1998-067A,2026-12-23T12:15:03.526272,15.49964450,.0006747,51.6328,83.0428,159.0065,201.1202,0,U,25544,999,60110,.81399E-4,.4187E-4,0
```

Set the clock close to the epoch under **Simulation → Physics → Earth & Sun** before placing it. For comparisons, check that both tools are showing the same UTC and using the same altitude reference. The importer runs SGP4 once to initialize the flight. It doesn't fetch updates from a tracking service.

## Read the orbit

Switch **Data** between Hidden, Compact and Detailed. Hover over a label or value for its definition. If the orbit is circular enough that a particular perigee would be arbitrary, the countdown can be unavailable.

In **Simulation → Physics**, J2 starts off and drag starts on. Clear or finish any active plan before changing the model. Switching drag off leaves your area and drag coefficient intact. Try toggling one effect at a time from the same saved state.

**R** returns to 1×. Manual thrust works at 30× or below. The warp limits depend on how many satellites are in the sandbox.

## Plan a burn

1. Track a satellite and open **Maneuvers**. Start a node and drag it around the orbit. Hold **Shift** or **Ctrl** for finer control. You can also type the time or scroll over the node in one-second increments.
2. Choose the direction. Prograde and retrograde change speed along the orbit. Normal and anti-normal tilt the plane. Radial in and out thrust along the Earth–satellite line.
3. Set duration and thrust scale. **Fine** narrows a slider around its current value. Use the step buttons for small changes, or type an exact value and press Enter to keep editing. Check the predicted orbit and remaining fuel. A ten-second burn takes ten simulated seconds to fly, and the spacecraft moves the whole time.
4. Choose **Place Node** to lock it in. Add up to four burns. Each new node gets a timeline based on the orbit predicted after the preceding burn.
5. Let the clock reach the burn window. The engine fires automatically. Compare the resulting orbit with the preview.

Sandbox craft start with unlimited fuel. Open **Engine** to configure propulsion and finite propellant. With finite fuel the spacecraft gets lighter as it burns, and the engine cuts off if the tank empties.

## Command a constellation

Track a member and press **F**. Fleet Operations opens on that constellation. Use the scope menu to narrow the list to a plane or switch to **All spacecraft**. Clicking a name inspects one satellite without moving the camera. Checking a box makes it a command recipient.

[See a 50-satellite burn in the gallery](Gallery.md#one-burn-fifty-orbits) or follow the smaller maneuver below.

### Try a fleet burn

1. Choose **Select constellation** to include every page. With a search or filter active, **Select matches** adds only matching rows. Check the selection count before continuing. Previously checked rows can be hidden by a filter.
2. For a fuel budget, open **More tools → Batch fuel → Use finite fuel**. This keeps the fuel already in each tank. The command mode is a separate setting.
3. Open **Choose command → Schedule maneuver → Prograde**. Try 10 m/s and a 60-second delay in Sandbox. The review updates as you type. Compare ignition, duration, fuel and the new perigee and apogee across the fleet.
4. Choose **View nodes**. The clock is held. One amber diamond marks the inspected ignition. **Previous** and **Next** change the preview while the checked recipients stay the same. **Fine** narrows the slider range. Hold a step button to repeat.
5. Press **F** to apply the draft to the review. Check the recipient count and confirm to schedule it. Use **Activity** to follow the batch or **View → Maneuvers** to inspect one satellite’s queue.

A delta-v order lets the sim calculate a different duration for each spacecraft. Editing duration in the node view changes the whole batch to a common number of seconds. Direction and engine settings stay fixed there.

### Choose where to burn

A simultaneous prograde burn on evenly spaced satellites raises the far side of each orbit in a different direction. To line up the burns within a plane, choose **Orbital position** and enter an angle measured along the orbit from its ascending node. Each satellite waits for its own crossing. **Next apogee** and **Next perigee** also lock the ignition slider. A circular orbit has no unique apogee or perigee.

### Match a reference orbit

Let the satellite on the desired orbit finish its burns. Select a plane or the whole constellation, then click the name of that satellite to inspect it. Open **Choose command → Match reference orbit**. The reference stays on its current path even if it’s checked.

**Restore slots** is the default for members of the same constellation. Each satellite gets two burns. The first puts it on a transfer orbit where it can gain or lose ground. The second matches the speed and direction of its assigned slot. A satellite already in place can skip both burns.

The reference sets the size, shape and tilt of the new orbits. The original layout sets the angle between planes and the spacing of satellites within and across them. In an oval orbit, spacing is measured in travel time. Satellites spread out near the low point where they fly faster.

The planner searches up to 48 hours ahead. **Prefer lower fuel use** allows longer coasts. Click it to favor an earlier arrival. Check the ready count before confirming. Only ready satellites receive orders. **View nodes** steps through both burns for each satellite.

In Ground control, each satellite waits for its own upload. It recalculates the transfer on receipt, so the actual arrival can change. Keep the reference coasting until everyone arrives. The planner targets spacing at arrival. It does not check for collisions along the way or correct later drift.

For other transfers, open **Match** in the review. **Heights only** matches the high and low points in each satellite’s current plane. **Same path** also requires a compatible plane and an aligned ellipse. Both leave the final spacing open.

### Follow a transfer in Earth Cam

The transfer panel opens automatically for **Restore slots**. Satellites stay under **Transferring** during the coast between burns. Once all uploads arrive, the countdown shows simulated time until the last scheduled burn ends. **Hide** leaves a compact progress bar.

**In position** means both burns were verified and the satellite is currently within 100 m of its assigned position with less than 0.05 m/s of velocity error. **View operation** opens the corresponding Activity grid. Select a satellite there to check its current error or find out why it stopped.

### Send commands through ground stations

Press **M**, open **Network → Presets**, choose **Global**, then **Replace draft → Apply network**. Close Ground Track. In Fleet Operations choose **More tools → Mode / Sandbox → Apply preset** to switch the scenario to Ground control. Manual thrust now requires a live station link. Telemetry remains live everywhere.

Each upload takes six simulated seconds including acknowledgement. An interrupted upload keeps completed progress. A satellite can execute an onboard order after it leaves contact.

| Burn timing in Ground control | What happens |
| --- | --- |
| Upon receipt | Wait for upload and any earlier onboard burns. This is the default. |
| Delay after receipt | Start the delay at each satellite’s acknowledgement. |
| Orbital position, node or apsis | Recalculate the next eligible crossing when the order arrives. |
| Simultaneous | Estimate when everyone can receive the order, then add a margin for a shared ignition. |
| Fixed time | Set the same ignition for everyone using a delay measured from submission. |

Flexible burns wait indefinitely by default. **Expires** sets a delivery deadline. **Simultaneous** and **Fixed time** require acknowledgement before ignition. A missed upload can leave some satellites behind while others execute. The forecast reserves no channels.

[Follow an upload in the gallery](Gallery.md#waiting-for-a-pass) to see which satellites are waiting, firing or verified.

Use **View → Uplinks** to check pending orders. **Await pass** means the 90-minute forecast found no delivery slot. An unsent order can be withdrawn from the outbox. Clearing an onboard queue requires a cancellation to arrive before the next burn. Switching back to Sandbox holds pending uploads while their deadlines keep running.

## Meet another satellite

Open **Rendezvous**, select the target, and look at both the closest approach and the relative speed. Passing a satellite at several kilometers per second makes for a very short visit.

- **Safe rendezvous** aims to match motion alongside the target.
- **Waypoint** lets you choose the offset and direction.
- **Intercept** aims for contact. A collision can remove both satellites.

Compare **Save fuel**, **Balanced** and **Start sooner**. **What Budget?** is available with unlimited fuel. Choose **Build Plan** to hold the simulation clock during review. Check the arrival speed, delta-v and burn schedule before **Start Plan**. Use **Cancel Plan** to try another approach.

## Will a station see it?

Press **M** to open Ground Track. The solid line runs forward in time and the dashed line runs backward. Earth keeps turning under the orbit, which is why the next lap usually misses the previous track.

1. Click the map to add a ground station. Click a satellite to follow it. Right-click a station to remove it.
2. Open **Communications**. Narrow the beam or raise the minimum elevation. A satellite can be above the horizon and still fail either test.
3. Switch the coverage layer from the selected footprint to the **Link heatmap**. The colors count overlapping links. They don't measure signal strength.
4. Open **Analysis** and compare the current coverage with the forecast. Inspect a pass for elevation and altitude over time. The forecast coasts under the selected physics and excludes future burns.

Station visibility uses the local WGS84 surface normal. Footprints and area heatmaps approximate coverage with circular regions. If a station sits right on a colored boundary, use the station's link status.

### Compare station layouts

Choose **Network** to edit a draft while the clock is held. Click the map to propose a site, or select a station to rename it, assign 1–16 channels, set a local elevation minimum or schedule an outage. **Presets** can replace the draft or merge sites into it. The NASA and ESA examples use approximate locations and simulated settings. The deep-space sites start disabled.

Use **Compare** to run the current network and the draft over the same 24 hours of coasting flight. Check how many spacecraft can receive an order in the first 30 minutes. A station with good coverage can still run out of channels. **Apply network** changes the live network. **Discard** leaves it alone. **Save network** keeps a reusable layout.

## Missions

**Open Tutorial** has 19 lessons across six topics. **Missions** has 18 flights, all available from the start.

| Topic | Flights | What you'll practice |
| --- | ---: | --- |
| Orbital Basics | 6 | Altitude, period, eccentricity and inclination |
| Multi-burn Maneuvers | 5 | Timing burns at different points in an orbit |
| Orbital Navigation | 3 | Meeting several orbital constraints at once |
| Rendezvous Basics | 4 | Matching position and velocity by hand |

Start with **A Little Higher**, then **Round It Out**. The first gets you up there. The second is about staying there. Difficulty changes starting conditions, tolerances and fuel budgets. Hints stay available. Review a completed flight with thrust locked or retry to improve your time, accuracy or delta-v.

Your sandbox pauses during a mission. If you're in Rendezvous, return to **Normal Mode** before opening Missions.

## Keep an experiment

**Esc** opens the simulation menu. **Ctrl+S** saves, **Ctrl+Shift+S** saves under a new name and **Ctrl+O** opens the library. Save manually when the exact instant matters. Time passing alone doesn't trigger the unsaved edits prompt.

Save between burns to keep each spacecraft’s remaining queue, the station network, partially transmitted commands and recent operation history. When you load the scenario, the clock starts paused. Review **Activity** and **Uplinks** before resuming.

Use **Settings → Open saves folder** for local files. Manual saves are compressed `.orbit` files. Use JSON export for an editable copy. Editor autosaves are stored separately. Stopping Play from the Unity toolbar can skip the save prompt.

## Build for Windows

Open **File → Build Profiles**, select Windows x86-64, include the OrbitSimulation scene and choose **Build And Run**. Keep the data folder and libraries alongside the executable.
