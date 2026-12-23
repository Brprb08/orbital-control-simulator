# First flight

[Home](../README.md) · [Sandbox guide](User-Guide.md) · [Physics](Orbital-Mechanics.md)

If you just want to see what happens when you burn prograde, open **Missions → A Little Higher** on Easy. The dashed ring is your target. If you want to put the satellite there yourself, keep going.

## Run the project

1. On **64-bit Windows**, [download the source](https://github.com/Brprb08/satellite-maneuver-simulation) or clone it.

   ```sh
   git clone https://github.com/Brprb08/satellite-maneuver-simulation.git
   ```

2. In Unity Hub, add the folder containing `Assets`, `Packages` and `ProjectSettings`. The [project version](../ProjectSettings/ProjectVersion.txt) is Unity **6000.0.28f1**.
3. Open [OrbitSimulation.unity](../Assets/Scenes/OrbitSimulation.unity) in the editor and press **Play**. If the menu opens, choose **Default simulation**.

The [Windows physics plugin](../Assets/Plugins/x86_64/) ships with the project. You can leave the C++ compiler out of this. If Unity reports a missing DLL, check that the whole `x86_64` folder came across with the clone.

For a standalone build, open **File → Build Profiles**, select Windows x86-64, include the OrbitSimulation scene and choose **Build And Run**. Keep the generated data and library files alongside the executable.

## Put something in orbit

Choose **Free Cam → Cartesian**. Use these values for a first pass.

| Field | Enter | What it means |
| --- | --- | --- |
| Position | `700,0,0` | 7,000 km from Earth's center |
| Mass | `500` | 500 kg |
| Radius | `2,2,2` | 2 m on each axis |

Click **Place Satellite → Circularize → Set Velocity**. You should see roughly **622 km** of altitude and **7,546 m/s** of speed. A lap takes about **97 minutes** of simulation time.

A heads-up on units. One Cartesian position unit is 10 km. In the Kepler and constellation forms, the same orbit takes a semi-major axis of **7,000,000 meters**. If you typed 622 into either form, you're going to have a bad time.

## Raise the orbit

1. Press **R** to return to 1×. Open the attitude controls and point prograde, along the direction of travel.
2. Apply a short burst of thrust. Watch **apogee**. Most of the change shows up on the other side of the orbit.
3. Stop thrusting, speed up and coast toward apogee. Switch to **Data / Detailed** for the countdown. Slow down again before you get there.
4. Burn prograde near apogee. Now watch **perigee** come up. Stop as the two readings approach each other.

It's pretty easy to go right past circular and end up with a new apogee on the opposite side. That's a good reason to try the same thing with a [maneuver node](User-Guide.md#plan-a-burn).

**Ctrl+S** saves the sandbox. Use **Ctrl+Shift+S** before an experiment if you'd like to keep both versions. Stopping Play directly from the Unity toolbar can skip the save prompt.
