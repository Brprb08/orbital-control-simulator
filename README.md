# Orbital Control Simulator

A real-time orbital mechanics sandbox built in Unity 6 with a native C++ flight model.

I used to watch SpaceX launches for the booster landings. At some point I realized I had no idea what the payload was doing by then.

So I put a gray sphere in orbit around another gray sphere, and then never really stopped working on this.

![Fifty satellites on different orbits around Earth after a simultaneous burn](docs/screenshots/atlas-constellation.png)

[Watch the demo](https://youtu.be/w0mEL8PJFN0?si=0LpU4MF2ve1I8Ath) · [Gallery](docs/Gallery.md) · [User guide](docs/User-Guide.md) · [Technical notes](docs/Technical.md)

The 50 satellites in that screenshot started out on five circular orbits, ten to a plane. I told them all to speed up by 640 m/s at the same time. Each burn raised the opposite side of the orbit. Since the satellites were spread out, the high points ended up all over the place.

Change the timing to **Ascending node** and each satellite waits until it crosses the equator heading north. The ten in each plane now burn at roughly the same place. [Try both from the same save](docs/User-Guide.md#try-a-fleet-burn).

## Flying it

You can spend quite a while with one satellite. Put it in orbit by hand or import real tracking data (TLE or GP). Point it where you want and fire the engine. Try the same burn with a different engine, a nearly empty tank or drag switched off.

You can also plan up to four burns ahead of time. Move the first one around the orbit and watch the rest of the flight plan change. The rendezvous planner can work out how to pull up alongside another satellite and match its motion.

With a constellation, you can fly one satellite out of formation, have the others [match its new orbit](docs/User-Guide.md#match-a-reference-orbit) or check which ones are drifting out of place. Station keeping lets you compare the cost of correcting the spacing with what happens if you leave it alone.

In **Ground control**, even sending the order takes some planning. A satellite might be over a station right now, out of range for the next hour or waiting for a free radio channel. You can [try a different station layout](docs/User-Guide.md#compare-station-layouts) against the same 24 hours of flight before you move anything.

## Run it

1. Clone or download the project on **64-bit Windows**. The compiled physics DLL is included.
2. Open it in Unity Hub with **Unity 6000.0.28f1**.
3. Open [OrbitSimulation.unity](Assets/Scenes/OrbitSimulation.unity) and press **Play**.

For a first flight, try **Missions → A Little Higher** on Easy, then **Round It Out**. There are 18 missions and a built-in tutorial. If you'd rather start in the sandbox, [here's a circular orbit you can set up by hand](docs/User-Guide.md#first-flight).

## How it works

At 2,500× time warp, 50 seconds of flight can fit inside one physics tick. A satellite can finish receiving a command, start a burn and shut the engine off before Unity draws another frame. C# handles the timing and batches the spacecraft for the C++ solver, which advances each one in double precision.

The [technical notes](docs/Technical.md) cover [how a save becomes a running scene](docs/Technical.md#saving-and-loading), [what happens inside a tick](docs/Technical.md#inside-a-physics-tick) and [how I check the results](docs/Technical.md#validation).
