# Orbital Control Simulator

A real-time orbital mechanics sandbox built in Unity 6 with a native C++ flight model.

I used to watch SpaceX launches for the booster landings. At some point I realized I had no idea what the payload was doing by then.

So I put a gray sphere in orbit around another gray sphere, and then never really stopped working on this.

![Fifty satellites following different paths around Earth after firing their engines at the same time](docs/screenshots/atlas-constellation.png)

[Watch the demo](https://youtu.be/w0mEL8PJFN0?si=0LpU4MF2ve1I8Ath) · [Screenshot gallery](docs/Gallery.md) · [User guide](docs/User-Guide.md) · [Technical notes](docs/Technical.md)

## What you can do

- **Fly a satellite.** Place it by hand or import a real orbit from tracking data (TLE or GP). Change the engine and fuel supply, or see how atmospheric drag and Earth’s equatorial bulge (J2) affect its path.
- **Plan a maneuver.** Schedule up to four engine burns and preview how changing their timing affects the orbit. The rendezvous planner can work out how to reach another satellite and match its speed and direction.
- **Run a constellation.** Press **F** to inspect a satellite, select a plane or command the whole fleet. Open **Activity** to see which satellites received the command and how closely each burn matched the plan.
- **Build a ground network.** Press **M** to place stations, try a preset or compare two layouts over 24 hours. Schedule an outage and see which spacecraft still get their orders.

## Run it

1. Clone or download this repository on **64-bit Windows**.
2. Open the project in Unity Hub with **Unity 6000.0.28f1**. The compiled physics DLL is included.
3. Load `Assets/Scenes/OrbitSimulation.unity` and press **Play**.

If you're new to orbits, try **Missions → A Little Higher** on Easy. Fire the engine briefly in the direction you’re traveling (a prograde burn) and watch which side of the orbit moves the most. Then try **Round It Out**. There are 18 missions and a built-in tutorial.

For a bigger experiment, [command a constellation](docs/User-Guide.md#command-a-constellation). Save with **Ctrl+S** between burns and come back to the same flight plan, station network and pending uploads.

## Under the hood

The native solver advances each satellite in double precision with adaptive Dormand–Prince 5(4) integration. Unity draws simple orbits analytically, runs numerical previews on the GPU with RK4 and uses the native solver for finite burns and drag-sensitive predictions. Smaller fleets can run at up to 2,500× time warp.

[Architecture and physics](docs/Technical.md) · [Command execution](docs/Technical.md#fleet-command-execution) · [Benchmarks](docs/Technical.md#performance) · [Validation](docs/Technical.md#validation)
