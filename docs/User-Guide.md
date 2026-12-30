# User guide

[README](../README.md) · [Gallery](Gallery.md) · [Technical notes](Technical.md)

[First flight](#first-flight) · [Fill the Gaps](#fill-the-gaps) · [Close approaches](#close-approaches) · [Placement](#place-a-satellite) · [Burns](#plan-a-burn) · [Rendezvous](#rendezvous) · [Fleet](#command-a-constellation) · [Ground control](#ground-control)

Choose **Missions** to jump into a flight, **Start with tutorial** for a walkthrough or **Start sandbox** to mess around. The Unity Editor starts in the sandbox by default. Click **Tutorial** there, or **Controls** during a mission, for a refresher.

## First flight

Open **Missions**. Under **Orbital Basics**, choose **A Little Higher** on **Easy** and click **Start mission**. You're in a circular orbit 400 km up. See if you can get the far side of it up to the dashed ring at 1,000 km.

1. Press **R** for 1× speed. Click **Resume** if paused.
2. Open **Attitude → Prograde**. Wait for the satellite to point in the direction it's moving.
3. Press **Hold to thrust** briefly, then let go. That's a burn. Watch **Apogee**, the high point of the orbit. Your current altitude will barely change.
4. Give it a few more short bursts. Stop when apogee is within 50 km of 1,000 km.

Want to plan it first? From a fresh **A Little Higher** on Easy, pause, open **Maneuvers → Plan burn** and choose **Prograde**. Set **Offset (s)** to `60`, **Duration (s)** to `9.64` and **Thrust scale** to `1`. Click **Schedule burn**, then **Resume**. Watch the preview turn into an orbit with apogee just under 1,000 km.

For **Round It Out** on Easy, you start at the high point. Try the same burn there and watch **Perigee**, the low point, come up instead. Choose **Missions** on the flight report to pick another flight. **Esc** takes you back one step while browsing. **Exit mission** takes you to the same mission group. Choose **Back to sandbox** when you finish.

### A few tougher flights

- **Orbital Navigation → One Chance** starts you on course to dip below 250 km. Raise your low point to 500 km before you get there and keep the high point at 1,100 km.
- **Orbital Navigation → Long Exposure** asks for a 105-minute lap with an eccentricity of 0.06. Two orbits can take the same time and have very different shapes.
- **Rendezvous Basics → Inclined Arrival** puts Relay in a tilted orbit 700 km up. Match its plane, catch it and stay alongside for 30 seconds.

## Fill the Gaps

Open **Missions → Constellations → Fill the Gaps** and choose **Design fleet**. On Normal, use up to 12 satellites to cover 90% of the North Atlantic grid **every hour** for a day. Each satellite also needs a pass over Fairbanks, Tromsø or Yakutsk in the first 90 minutes.

Drag Earth to rotate the fleet. Click a satellite to highlight its plane. Hollow markers are behind Earth. **Phase** staggers neighboring planes and skips positions that would overlap at launch.

Choose **Coverage map** or pick an hour. Orange cells still need a pass. Each green cell counts once, even if all 12 satellites see it. **Find missed** shows the first 90 minutes for a satellite that never reached a station. Try changing the inclination or phase.

The preview is an estimate. **Run 24 h** launches the fleet at 2,500×. Watch the satellites and station links in Earth Cam. Press **M** to watch the current hour. The report uses the actual flight. **Redesign** keeps your layout so you can change one thing and try again.

**Dead Air** gives you the same job, except Yakutsk goes offline an hour in. Everyone needs a pass over Fairbanks or Tromsø between 01:00 and 02:30. Earlier passes don't count. On Hard, hit 98% every hour with at most 10 satellites in **Fill the Gaps** or 9 in **Dead Air**.

## Close approaches

Two orbits can cross all day without the satellites ever getting near each other. In sandbox, the sim checks where they'll be **at the same time**, even with orbit lines off. It looks up to 45 minutes ahead, stopping at the next burn or impact.

If a pair is headed within 2 km, the sim pauses. **Inspect** shows both spacecraft at closest approach. Click the direction, delta-v or ignition time to try another burn. Compare the two distances before sending it. **On alert** switches future warnings between pause and 1×. **Dismiss** shrinks the warning to **Approach** so you can come back to it.

Try these under **Missions → Constellations** on Normal. You get 4 m/s of velocity change for the whole avoidance maneuver. Easy gives you 8 m/s, Hard just 2.

- **Close Call** starts with an 80 m miss. Give Relay at least 1,000 m of room.
- **Knock-on Effect** gives you the same problem with 12 satellites on survey duty. Keep 98% of the North Atlantic grid covered over the hour. Press **M** to see what you're missing.
- **Last Window** gives you one channel and about eight seconds of contact. Look for **ACK**, the signal that your order made it aboard. **Defer order** previews what happens if the other burn has to wait. Its deadline stays put. Sending commits both choices.

## Sandbox controls

| Control | Action |
| --- | --- |
| **Track Cam** / **Satellite Cam** / **Earth Cam** | Leave Free Cam, follow a satellite or center the view on Earth |
| **Fit orbit** | Fit the tracked orbit and burn preview between the open panels. Keeps your current view angle in Satellite Cam and Earth Cam |
| **Free Cam** | Move with **WASD**, up with **Space**, down with **Left Ctrl**. Hold the right mouse button to look around |
| **R** | Return to 1× speed |
| **F** | Open Fleet Operations |
| **M** | Open Ground Track |
| **Ctrl+S** / **Ctrl+Shift+S** / **Ctrl+O** | Save, save a copy or open the library |

**Pause** stops the clock. You can still plan and schedule burns while paused. Click **Resume** to fly them or to use manual thrust.

Save between burns. Loading pauses the clock and restores scheduled maneuvers and partial uploads.

## Place a satellite

You can fly the satellites already in orbit or add your own from the placement dropdown in **Free Cam**.

- **Cartesian** uses 10 km per position unit, measured from Earth's center. For a circular orbit about 622 km up, enter position `700,0,0`, mass `500` and radius `2,2,2`. Click **Place Satellite → Circularize → Set Velocity**. **Edit inputs** takes you back to the original numbers before you commit.
- **Kepler** takes orbital elements. The semi-major axis for that same orbit is `7000000` meters.
- **TLE / GP** starts a satellite from real tracking data. Set the date under **Simulation → Physics → Earth & Sun** close to the date in the record, then paste TLE lines, GP CSV or GP JSON. From there the sim flies it just like any other satellite.
- **Constellation** sets up multiple planes and the spacing within each one. [Example with 50 satellites](Gallery.md#burn-timing).

## Plan a burn

Press **R** for 1× speed. For a manual burn, choose **Attitude → Prograde**, wait for the turn to finish and press **Hold to thrust**. Release to stop.

1. To schedule a burn, open **Maneuvers → Plan burn** and choose a direction.
2. Enter **Offset (s)** or drag the marker along the orbit. The offset counts from the moment you opened the draft. **Ignition in** shows how long you have left. On a closed orbit, passing the first draft marker moves ignition to the next lap. Use **Fine** for smaller slider and button steps.
3. Adjust **Duration (s)** and **Thrust scale**. Check the predicted orbit, then click **Schedule burn**.
4. Choose **Add next burn**. **Wait (s)** counts from the end of the previous burn. On a closed orbit you can set a wait of up to two laps. Try a prograde burn at the new high point to raise perigee and round out the orbit. You can queue four burns. The thrust scale applies to the sequence.

Under **Engine** you can swap engines, adjust thrust and specific impulse or turn off **Unlimited fuel**. With finite fuel the satellite gets lighter as it burns, so the same thrust accelerates it more.

## Rendezvous

Track the spacecraft making the approach. Open **Rendezvous**, select the target and choose **Safe rendezvous → Build Plan**. Check separation and relative speed together. Passing a few meters from another satellite at several kilometers a second makes for a pretty short visit.

Try **Save fuel** and **Start sooner** under **Settings** to compare plans. **Start Plan** schedules the approach. **Intercept** can destroy both spacecraft.

## Command a constellation

Press **F**. Click a name to inspect a satellite. Use the checkboxes or **Select constellation** to choose recipients. With no boxes checked, commands go to the inspected satellite.

- **Choose command → Schedule maneuver** sets direction, timing and delta-v (the change in velocity from the burn). **Use delta-v** and **Use seconds** switch units. **Edit burn in 3D → Fit burn** brings the marker into view. Moving it changes the burn for the whole selection.
- **Choose command → Match reference orbit** uses the inspected satellite as the reference. **Restore slots** keeps the constellation's plane offsets and spacing.
- **View → Propulsion** shows fuel remaining as a percentage of the starting load.

### Check constellation spacing

Inspect a member and open **More tools → Station keeping → Preview corrections**. This checks the full constellation, including filtered rows. **Review all planes** shows the proposed burns and total fuel cost.

## Ground control

In **Sandbox**, orders go straight onto the satellite's schedule. In **Ground control**, a station has to upload each order. That takes five seconds of radio contact plus one for the satellite to acknowledge it. If the link drops, the upload picks up where it left off. Once the order's aboard, the satellite can fire out of range. Manual thrust needs a live link.

### Try a network before using it

1. Press **M** and open **Network setup → Presets → Global → Replace draft**. **Live** is the network you're using. **Draft** is the one you're trying out.
2. Open **Results → By spacecraft**. Which satellites will come within range of a station in the next 24 hours?
3. Back in **Results**, choose **Test uploads**, enter `60` minutes and click **Run test**. Which satellites could get an order in the next hour? The test starts with an empty queue and sends no real orders.

A satellite whose first pass is two hours away counts toward today's coverage and misses the one-hour deadline. Even one in range can miss if all the channels are busy. [Here's what happened with 50 satellites](Gallery.md#ground-control).

### Send orders through the stations

Click **Apply network** to make the draft live, then close the map. Press **F** and choose **More tools → Mode / Sandbox**. When you see **Switch to Ground control?**, click **Apply preset**.

Select your satellites and open **Choose command → Schedule maneuver**. **Fixed time** requires acknowledgement before ignition. **Upon receipt** can wait indefinitely unless you set **Expires**. The 24-hour forecast doesn't set a deadline.

| Where to check in Fleet Operations | What it shows |
| --- | --- |
| **Ground log → Pending uploads** | First queued order per satellite, reason for the wait and next predicted pass |
| **Ground log → Missed uploads** | Satellites whose last upload failed or expired without acknowledgement, even if a link is available now |
| **Activity → Operation history** | Delivery and burn results for a specific fleet command |
