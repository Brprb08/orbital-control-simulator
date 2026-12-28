# User guide

[README](../README.md) · [Gallery](Gallery.md) · [Technical notes](Technical.md)

[First flight](#first-flight) · [Placement](#place-a-satellite) · [Burns](#plan-a-burn) · [Rendezvous](#rendezvous) · [Fleet](#command-a-constellation) · [Ground control](#ground-control)

The Unity Editor starts in the sandbox by default. If you see the main menu, choose **Default simulation**. **Open Tutorial** walks you through the controls.

## First flight

Open **Missions**, choose **A Little Higher** on **Easy** and click **Start mission**. You're in a circular orbit 400 km up. See if you can get the far side of it up to the dashed ring at 1,000 km.

1. Press **R** for 1× speed. Click **Resume** if paused.
2. Open **Attitude → Prograde**. Wait for the satellite to point in the direction it's moving.
3. Hold **Use Thrust** briefly, then let go. That's a burn. Watch **Apogee**, the high point of the orbit. Your current altitude will barely change.
4. Give it a few more short bursts. Stop when apogee is within 50 km of 1,000 km.

For **Round It Out** on Easy, you start at the high point. Try the same burn there and watch **Perigee**, the low point, come up instead. Exit the mission to get back to your sandbox.

## Sandbox controls

| Control | Action |
| --- | --- |
| **Track Cam** / **Earth Cam** | Follow a satellite or center the view on Earth |
| **Fit orbit** | Zoom to fit the orbit in Track Cam or Earth Cam |
| **Free Cam** | Move with **WASD**, up with **Space**, down with **Left Ctrl**. Hold the right mouse button to look around |
| **R** | Return to 1× speed |
| **F** | Open Fleet Operations |
| **M** | Open Ground Track |
| **Ctrl+S** / **Ctrl+Shift+S** / **Ctrl+O** | Save, save a copy or open the library |

Save between burns. Loading pauses the clock and restores scheduled maneuvers and partial uploads.

## Place a satellite

You can fly the satellites already in orbit or add your own from the placement dropdown in **Free Cam**.

- **Cartesian** uses 10 km per position unit, measured from Earth's center. For a circular orbit about 622 km up, enter position `700,0,0`, mass `500` and radius `2,2,2`. Click **Place Satellite → Circularize → Set Velocity**.
- **Kepler** takes orbital elements. The semi-major axis for that same orbit is `7000000` meters.
- **TLE / GP** starts a satellite from real tracking data. Set the date under **Simulation → Physics → Earth & Sun** close to the date in the record, then paste TLE lines, GP CSV or GP JSON. From there the sim flies it just like any other satellite.
- **Constellation** sets up multiple planes and the spacing within each one. [Example with 50 satellites](Gallery.md#burn-timing).

## Plan a burn

In **Track Cam**, press **R** for 1× speed. For a manual burn, choose **Attitude → Prograde**, wait for the turn to finish and hold **Use Thrust**.

1. To schedule a burn, open **Maneuvers → Prograde → Setup**.
2. Drag the marker along the orbit to where you want the engine to start. Hold **Shift** or **Ctrl** for finer adjustments.
3. Set **Duration** to a few seconds and watch the predicted apogee change as you adjust the thrust scale. **Place Node** schedules the burn. It'll fire automatically when the clock reaches it.
4. Choose **Add Next Node** and drag the second marker to the high point of the new orbit. Try raising perigee until the orbit is round again. You can queue four burns.

Under **Engine** you can swap engines, adjust thrust and specific impulse or turn off **Unlimited fuel**. With finite fuel the satellite gets lighter as it burns, so the same thrust accelerates it more.

## Rendezvous

Track the spacecraft making the approach. Open **Rendezvous**, select the target and choose **Safe rendezvous → Build Plan**. Check separation and relative speed together. Passing a few meters from another satellite at several kilometers a second makes for a pretty short visit.

Try **Save fuel** and **Start sooner** under **Settings** to compare plans. **Start Plan** schedules the approach. **Intercept** can destroy both spacecraft.

## Command a constellation

Press **F**. Click a name to inspect a satellite. Use the checkboxes or **Select constellation** to choose recipients. With no boxes checked, commands go to the inspected satellite.

- **Choose command → Schedule maneuver** sets direction, timing and delta-v (the change in velocity from the burn). **Edit burn in 3D** changes the burn for the whole selection.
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
