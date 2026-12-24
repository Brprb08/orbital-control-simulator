# Orbital Control Simulator

A real-time orbital mechanics sandbox built in Unity 6 with a native C++ flight model.

I used to watch SpaceX launches for the booster landings. At some point I realized I had no idea what the payload was doing by then.

So I put a gray sphere in orbit around another gray sphere, and then never really stopped working on this.

![Full orbit of Elliptical in Earth Cam with the compact flight HUD](docs/screenshots/elliptical-earth.png)

[Watch the demo](https://youtu.be/w0mEL8PJFN0?si=0LpU4MF2ve1I8Ath) · [Screenshot gallery](docs/Gallery.md)

You can fly a single satellite manually, bring in a real orbit from TLE or GP data, or make a constellation and test out ground coverage.

## What I built

- **Flight physics**: A double-precision C++ solver advances each satellite with adaptive Dormand–Prince 5(4) integration. You can switch J2 and atmospheric drag on independently and run smaller fleets at up to 2,500× timescale.
- **Trajectory prediction**: Unity draws simple orbits analytically, runs numerical previews on the GPU with RK4 and uses the native solver for burns and drag-sensitive predictions.
- **Maneuvers and rendezvous**: Queue up to four burns, preview the resulting orbit or have the planner work out how to reach another satellite and match its velocity.
- **Ground operations** : Build a constellation, place ground stations and forecast contact windows as Earth rotates beneath the orbits. Narrow the antenna beam and the gaps open up.

## Run it

1. Clone or download this repository on **64-bit Windows**.
2. Open the project in Unity Hub with **Unity 6000.0.28f1**. The compiled physics DLL is included.
3. Load `Assets/Scenes/OrbitSimulation.unity` and press **Play**.

If you're new to orbits, try **Missions → A Little Higher** on Easy. Give it a short prograde burn and watch which side of the orbit moves the most. Then try **Round It Out**. There are 18 missions and a built-in tutorial.

## Documentation

[Technical README](docs/Technical.md) — Architecture, orbital mechanics, benchmarks and validation.

[User guide](docs/User-Guide.md) — First flight, controls, imports, mission planning and saves.
