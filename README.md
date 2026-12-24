# Orbital Control Simulator

A real-time orbital mechanics sandbox built in Unity 6 with a native C++ flight model.

I used to watch SpaceX launches for the booster landings. At some point I realized I had no idea what the payload was doing by then.

So I put a gray sphere in orbit around another gray sphere. Things got a little out of hand.

![Six Atlas orbital planes crossing over Africa at the edge of daylight](docs/screenshots/atlas-over-africa.png)

[Watch the demo](https://youtu.be/w0mEL8PJFN0?si=0LpU4MF2ve1I8Ath) · [Screenshot gallery](docs/Gallery.md)

You can fly a single satellite by hand, bring in a real orbit from TLE or GP data, or put 1,000 satellites up there and see how much of Earth you can cover.

When you schedule a 15-second burn, the engine actually fires for 15 simulated seconds. Gravity keeps acting, the spacecraft keeps moving, and if you only brought enough fuel for 12 seconds, well, you get 12.

## What I built

- **Flight physics** — A double-precision C++ solver advances each satellite with adaptive Dormand–Prince 5(4) integration. You can switch J2 and atmospheric drag on independently and run smaller fleets at up to 2,500×.
- **Trajectory prediction** — Unity draws simple orbits analytically, runs numerical previews on the GPU with RK4 and uses the native solver for burns and drag-sensitive predictions.
- **Maneuvers and rendezvous** — Queue up to four burns, preview the resulting orbit or have the planner work out how to reach another satellite and match its velocity.
- **Ground operations** — Build a constellation, place ground stations and forecast contact windows as Earth rotates beneath the orbits. Narrow the antenna beam and watch the gaps open up.

One of my favorite tests flies the same four burns at 1× and 2,500×. After 6,000 simulated seconds, the two runs ended up about a millimeter apart. That tells me a lot about the timing code. It tells me very little about where the actual ISS will be tomorrow.

## Run it

1. Clone or download this repository on **64-bit Windows**.
2. Open the project in Unity Hub with **Unity 6000.0.28f1**. The compiled physics DLL is included.
3. Load `Assets/Scenes/OrbitSimulation.unity` and press **Play**.

If you're new to orbits, try **Missions → A Little Higher** on Easy. Give it a short prograde burn and watch which side of the orbit moves the most. Then try **Round It Out**. There are 18 missions and a built-in tutorial.

## Documentation

[Technical README](docs/Technical.md) — Architecture, orbital mechanics, benchmarks and validation.

[User guide](docs/User-Guide.md) — First flight, controls, imports, mission planning and saves.
