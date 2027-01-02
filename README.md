# Orbital Control Simulator

Fly a single spacecraft by hand, plan a multi-burn rendezvous, or run a 50-satellite constellation through a network of ground stations. Take on **26 missions** or import real satellite orbits into the sandbox.

[Demo](https://youtu.be/w0mEL8PJFN0) · [Download](https://github.com/Brprb08/orbital-control-simulator/releases) · [Controls](docs/User-Guide.md) · [Gallery](docs/Gallery.md) · [Technical notes](docs/Technical.md)

![Planning a burn over Antarctica with the projected orbit and changes to flight data visible](docs/screenshots/maneuver-planner.png)

## Flight and rendezvous

Start from scratch or load a real orbit from TLE or GP data. Fly manually or queue up to four burns. Drag a burn along the orbit to preview the new trajectory, then jump to ten seconds before ignition.

Plan an approach to another spacecraft and track both separation and relative speed. In one run, three burns brought two satellites from **12,398 km apart** to **136 m apart** at a relative speed of **0.14 m/s**.

## Ground control

Place ground stations, choose how many radio channels each has and check upcoming contact windows. Reorder queued commands to get a burn confirmed before ignition, even if the spacecraft will be out of range when it fires.

For imaging surveys, you can see what each satellite has stored and how old the latest imagery is across the survey area. Use the map to decide which satellite should downlink next.

## Constellations

Choose the number of orbital planes, set the spacing between satellites and measure how much of a region the fleet covers each hour. Track drift and plan station-keeping burns to return satellites to their assigned positions.

You can schedule a maneuver across the fleet for a common time or a shared point in each orbit. In a test with ten satellites in each of five circular orbits, a simultaneous 640 m/s burn produced **50 distinct orbits**. Repeating the burn at each satellite’s northbound equator crossing preserved **five shared orbits**.

| Fleet Operations | North Atlantic survey planning |
| --- | --- |
| ![Managing five spacecraft in Fleet Operations](docs/screenshots/ui-fleet.png) | ![Setting up a survey grid in Ground Track](docs/screenshots/ui-survey.png) |

## Under the hood

Maneuver previews and live flight share a custom **double-precision C++ orbital dynamics engine** with adaptive Dormand–Prince 5(4) integration. At 2,500× time warp, the engine splits simulation steps at command confirmations, ignition and shutdown.

In a two-body benchmark with J2 and drag disabled, the final position after 100 circular orbits at a radius of 7,000 km was **5.48 mm** from an independent Kepler solution. [Physics, validation and build notes](docs/Technical.md)

## Run it

[Download a desktop build](https://github.com/Brprb08/orbital-control-simulator/releases) for Windows, Linux or macOS under **Assets**. Extract the whole platform ZIP and open **OrbitalControlSimulator**. No Unity install required.

I've tested the Windows build and tried Linux in WSL. The Mac build is untested and hasn't been notarized yet.

To run from source, open the project in Unity Hub with Unity 6000.0.28f1, load `Assets/Scenes/OrbitSimulation.unity` and press **Play**.

## Why I built it

I used to watch SpaceX launches for the booster landings. At some point I realized I had no idea what the payload was doing by then.

So I put a gray sphere in orbit around another gray sphere, and then never really stopped working on this.
