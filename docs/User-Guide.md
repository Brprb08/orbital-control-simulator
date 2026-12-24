# Sandbox guide

[← Back to README](../README.md)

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
3. Set duration and thrust scale. Check the predicted orbit and remaining fuel. A ten-second burn takes ten simulated seconds to fly, and the spacecraft moves the whole time.
4. Choose **Place Node** to lock it in. Add up to four burns. Each new node gets a timeline based on the orbit predicted after the preceding burn.
5. Let the clock reach the burn window. The engine fires automatically. Compare the resulting orbit with the preview.

Sandbox craft start with unlimited fuel. Open **Engine** to configure propulsion and finite propellant. With finite fuel the spacecraft gets lighter as it burns, and the engine cuts off if the tank empties.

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

Use **Settings → Open saves folder** for local files. Manual saves are compressed `.orbit` files. Use JSON export for an editable copy. Editor autosaves are stored separately. Stopping Play from the Unity toolbar can skip the save prompt.

## Build for Windows

Open **File → Build Profiles**, select Windows x86-64, include the OrbitSimulation scene and choose **Build And Run**. Keep the data folder and libraries alongside the executable.
