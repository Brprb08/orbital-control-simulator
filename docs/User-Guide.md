# Flying the simulator

[README](../README.md) · [Gallery](Gallery.md)

Choose **Default simulation** to open the sandbox. You can fly the satellites already there. **Track Cam** follows one, **Earth Cam** backs up to show the orbit and **Free Cam** is where you add your own.

## First flight

In **Free Cam**, cycle the placement mode to **Cartesian**. Enter position `700,0,0`, mass `500` and radius `2,2,2`. Leave fuel blank for 100 kg. Choose **Place Satellite → Circularize → Set Velocity**.

You should be about **622 km up**, moving at **7,546 m/s**. If the position looks odd, one Cartesian unit is 10 km measured from Earth's center. The same circle in the Kepler form takes a semi-major axis of `7000000` meters.

Press **R** for 1× speed. Open **Attitude**, choose **Prograde**, let the satellite turn and tap **Use Thrust**. Watch **apogee**, the high point. Most of the change happens on the opposite side of Earth.

Switch **Data** to **Detailed** and speed up until you're almost at apogee. Press **R** again and give it another short burst. This time **perigee**, the low point, comes up. It's easy to overshoot and put the high point right back on the other side.

To practice that second burn, open **Missions** and use **Next** to find **Round It Out**. **Open Tutorial** walks through the controls.

## Plan a burn

If the flight controls disappear when you pause, resume at 1×. The fleet editor and rendezvous review hold the clock for you.

1. In **Track Cam**, choose **Maneuvers → Prograde → Setup**. Drag the node to where you want the engine to start. Hold **Shift** for a smaller movement or **Ctrl** for a finer one.
2. Set the duration and thrust scale. Try a few seconds first. **Fine** narrows the slider around the current value. You can type the exact number too.
3. Click **Place Node**. Use **Add Next Node** for the second burn and move it near the high point of the new orbit. You can queue up to four burns.
4. Let the clock run. Each burn starts automatically, and the satellite keeps moving while the engine fires.

**Engine** has presets and editable thrust and specific impulse fields. Try the same ten seconds with **Standard** and **Ion**. At 1× thrust the ion engine produces just 0.237 N. Check the delta-v readout to see the difference. Changing presets leaves the throttle and fuel settings alone.

## Command a constellation

To match the gallery, start in Sandbox and turn **J2 perturbation** and **Atmospheric drag** off under **Simulation → Physics**. In **Free Cam → Constellation**, try this setup. Each of the five circular orbits starts with ten satellites spaced 36° apart. RAAN spread sets how far around the equator the planes are distributed.

| Setting | Value |
| --- | --- |
| Planes / satellites per plane | 5 / 10 |
| Dry mass / fuel per satellite | 520 kg / 180 kg |
| Semi-major axis / eccentricity | `10490137` m / 0 |
| Inclination / RAAN spread | 26° / 360° |
| Walker phase | 1 |
| Starting RAAN / argument of perigee / anomaly offset | 0° / 0° / 12° |

Place the constellation, track a member and press **F**. Click a name to inspect a satellite. Check its box to include it in the next command. **Select constellation** covers every page. If you've filtered the list, **Select matches** adds the matching rows. Check the count because earlier selections can be hidden.

<details>
<summary>Finding a satellite in Fleet operations</summary>

![Fleet overview with the inspected satellite at right and selection boxes at left](screenshots/fleet-overview.png)

</details>

### Try a fleet burn

1. In **Sandbox**, select the constellation and open **Choose command → Configure propulsion**. Enter 9,000 N, 345 s specific impulse and a 1× multiplier. Confirm, then use **More tools → Batch fuel → Use finite fuel**.
2. Save with **Ctrl+S** before scheduling anything. Make sure all 50 are selected, then open **Choose command → Schedule maneuver → Prograde**. Leave **Simultaneous** and the 60-second delay in place. Enter **640 m/s** for delta-v, the speed you'll add with this burn.
3. Click **Edit burn in 3D** or a row in the review. Choose **Show all orbits**. The high points fan out around Earth. **Previous** and **Next** change the satellite you're looking at. **Your edits still apply to all 50.**
4. Press **F** to return to review. With these settings expect about 121 kg of fuel per satellite and an apogee around 9,975 km. Check the ready count before confirming. **Activity** follows the batch. **View → Maneuvers** shows individual schedules.
5. Load the save with **Ctrl+O**, resume and repeat with **Burn timing → Ascending node**. Each satellite waits for its own northbound equator crossing. Give the fleet about three hours of simulation time to finish. Compare both runs at the same elapsed time in Earth Cam. You should see five distinct ellipses after the ascending node burns.

### Choose where to burn

For a burn tied to a crossing, **Show all planes** previews one spacecraft per plane. The event sets the ignition time, so the time slider locks. **Orbital position** takes an angle from the ascending node. **Next apogee** and **Next perigee** need a distinct high and low point.

<details>
<summary>Why the two previews show different numbers of paths</summary>

**Simultaneous** can show the orbit of every recipient. Look for **All orbits** next to the navigation buttons.

![A timed burn with all 50 predicted paths visible](screenshots/fleet-nodes.png)

**Ascending node** shows one representative per plane. The editor still calculates every satellite's burn separately. Check **Editing all 50** before returning to review.

![A northbound crossing with the editor set to one example per plane](screenshots/fleet-nodes-ascending.png)

</details>

You can change direction on either screen. For a prograde or retrograde burn, try **Target altitude → Find delta-v**. It solves for the apogee or perigee of the spacecraft in view. Everyone gets that same delta-v, so check the other rows before confirming. Circularizing takes a separate burn.

**Edit Orbit** is handy for setting up a test. Applying it changes the orbit directly and can clear existing plans.

<details>
<summary>Comparing the current and proposed orbits</summary>

![Edit Orbit shows the original circle in blue and the proposed ellipse in gold](screenshots/edit-orbit.png)

</details>

### Match a reference orbit

Let one satellite finish moving to the orbit you want. Select the recipients, then click the name of that satellite to inspect it. Open **Choose command → Match reference orbit**. The inspected satellite stays on its orbit even if you checked its box.

**Restore slots** uses the reference orbit's size, shape and tilt while keeping the layout's plane offsets and spacing. Each satellite that needs to move gets a transfer burn and a second burn to settle into its slot. The fleet can look pretty disorganized in between. Check the last arrival time in Earth Cam and leave the reference coasting.

To copy only apogee and perigee, choose **Heights only**. **Same path** also needs compatible planes and aligned orbits. Neither assigns a final slot.

## Send commands through ground stations

Start with the pre-burn save. Press **M** for Ground Track. Choose **Network → Presets → Global → Replace draft → Apply network**. Close the map. Press **F** and choose **More tools → Mode / Sandbox → Apply preset** to switch to Ground control.

Resume if the clock is paused. Try the fleet burn again with **25 m/s** and **Upon receipt**. Queue the orders even if some satellites are offline. Open **View → Uplinks** to see who's waiting for a pass or a free channel. Each upload needs six seconds of contact. Progress carries over if the link drops. Once the order is aboard, the satellite can burn out of range. Manual thrust needs a live link.

| Timing | When the engine starts |
| --- | --- |
| Upon receipt | As soon as the upload and earlier orders allow |
| Delay after receipt | After each satellite's own countdown, starting at acknowledgement |
| Orbital event | At the next eligible crossing calculated on receipt |
| Simultaneous | At a shared time suggested from predicted deliveries plus a margin |
| Fixed time | At a shared time you set relative to submission |

**Await pass** means the 90-minute forecast couldn't find a slot. Flexible orders can wait indefinitely unless you set **Expires**. For a shared ignition, anyone who misses the deadline sits out. The rest can still fire.

<details>
<summary>Reading the upload times before you confirm</summary>

![The first satellite can receive its order in six seconds and the fourth has to wait over ten minutes](screenshots/fleet-review.png)

P01-05 and P01-06 both have contact with GS05 and can fire in six seconds. P01-07 has a link to GS06 but has to wait twelve seconds. Check **Ignition from now** even if everyone you picked has a link.

</details>

### Compare station layouts

In **Network**, try adding a site to the draft or taking a busy station offline. **Compare** runs both layouts over the same 24 hours, coasting without future burns. Check how many satellites can receive an order in the first 30 minutes. **Apply network** keeps the changes. **Discard** leaves the original sites alone.

If a station links sooner than expected, check **Communications**. A **Locked** elevation comes from the station itself. Choose **Edit in Network** to change it, or clear the local value and apply the network to use the global setting. The heatmap counts overlapping links, so a brighter patch doesn't mean a stronger signal.

## Check constellation spacing

Inspect a member in **F → Overview**. Choose **Review → Preview corrections** when a warning appears, or **More tools → Station keeping → Preview corrections** anytime. This checks the entire constellation, including satellites outside your filter.

If one member of a ten-satellite plane moves 1° ahead, the gaps on either side become 35° and 37°. One correction may fix both. On an elliptical orbit the sim uses travel time, so the satellites can look farther apart near perigee and still be right on time.

- **Review plane** means the sim can't tell which group moved. Choose **Compare whole plane** to try different references. **Slot spread** measures how far apart the slot errors are. If everyone is 2° ahead, the spread is zero.
- **Review all planes** combines the proposed fixes. Check which satellites made the list. Fuel and delta-v at the top are totals. **Preview in 3D** lets you inspect the burns before you confirm.
- In Ground control, each satellite plans its correction after its own upload. **Deferred** means it'll try again. The times and costs in review are estimates.

Afterward, check **Activity**. **Burns verified** means the engine delivered the planned delta-v. **Arrival on target** checks position and velocity when the second burn ended. **Now** shows how the satellite is spaced relative to its neighbors.

## Meet another satellite

Track the one you want to fly. Open **Rendezvous**, select a target and choose **Safe rendezvous**, then **Build Plan**. Check separation and relative speed together. Passing within a few meters at several kilometers per second makes for a very short visit.

**Settings** lets you trade fuel against time. Try **Save fuel** and **Start sooner** from the same save. **Start Plan** schedules the approach. **Waypoint** lets you choose an offset. **Intercept** aims for contact and can destroy both spacecraft.

<details>
<summary>Reading a rendezvous plan</summary>

![A two-burn plan with the current distance and predicted pass at right](screenshots/rendezvous.png)

In this example the two paths almost overlap at Earth scale. Read **Now** and **Planned pass** on the right. The pass is a prediction until you start the plan and fly it.

</details>

## Keep an experiment

**Ctrl+S** saves, **Ctrl+Shift+S** saves a new copy and **Ctrl+O** opens the library. Save between burns. The remaining maneuvers, station network and even a partially uploaded order come back with the clock paused. Save manually if you want a particular instant. Letting time pass alone won't trigger the unsaved changes prompt.

For a comparison, load the same starting orbit twice. Under **Simulation → Physics**, change only J2 (Earth's equatorial bulge) or drag. Finish or clear active plans first.

<details>
<summary>Import a real orbit from TLE or GP data</summary>

In Free Cam, choose **Paste TLE / GP**. Paste a two-line element set, GP CSV or GP JSON and supply the dry mass and optional fuel per satellite. For this ISS example, set the clock under **Simulation → Physics → Earth & Sun** close to the date in the record.

```csv
OBJECT_NAME,OBJECT_ID,EPOCH,MEAN_MOTION,ECCENTRICITY,INCLINATION,RA_OF_ASC_NODE,ARG_OF_PERICENTER,MEAN_ANOMALY,EPHEMERIS_TYPE,CLASSIFICATION_TYPE,NORAD_CAT_ID,ELEMENT_SET_NO,REV_AT_EPOCH,BSTAR,MEAN_MOTION_DOT,MEAN_MOTION_DDOT
ISS (ZARYA),1998-067A,2026-12-23T12:15:03.526272,15.49964450,.0006747,51.6328,83.0428,159.0065,201.1202,0,U,25544,999,60110,.81399E-4,.4187E-4,0
```

The importer uses SGP4 to find the starting state at the simulation time. After placement the satellite flies under the same physics as anything you built by hand.

</details>

<details>
<summary>Local files and Windows builds</summary>

Use **Esc → Save settings → Open saves folder** for the compressed `.orbit` files. JSON export gives you an editable copy. Stopping Play from Unity's toolbar can skip the save prompt.

To build a standalone player, open **File → Build Profiles**, choose Windows x86-64, include the OrbitSimulation scene and use **Build And Run**. Keep the data folder and libraries beside the executable.

</details>
