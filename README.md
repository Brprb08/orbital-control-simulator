# Orbital Control Simulator

Fly a satellite by hand, plan a rendezvous or run a whole constellation from the ground. Built in Unity for Windows, Linux and macOS.

I used to watch SpaceX launches for the booster landings. At some point I realized I had no idea what the payload was doing by then.

So I put a gray sphere in orbit around another gray sphere, and then never really stopped working on this.

[Watch the demo](https://youtu.be/w0mEL8PJFN0) · [Download and run](#run-it) · [User guide](docs/User-Guide.md) · [Gallery](docs/Gallery.md) · [Technical notes](docs/Technical.md)

Five circular orbits, ten satellites on each. I told all 50 to speed up by 640 m/s.

| All 50 fire at once | Each fires as it crosses the equator heading north |
| --- | --- |
| ![Fifty different orbits around Earth](docs/screenshots/atlas-constellation.png) | ![The same 50 satellites sharing five orbits](docs/screenshots/atlas-northbound.png) |

Speeding up raises the opposite side of your orbit. Trouble is, everybody's got a different idea of where the opposite side is.

I got 50 different orbits. I reloaded the save and set [Burn timing → Ascending node](docs/Gallery.md#burn-timing) so they'd fire at the same spot on each orbit. Back to five orbits. Ellipses this time.

## Flying one satellite

There are 26 missions. I'd start with [A Little Higher](docs/User-Guide.md#first-flight) on Easy. Raise one end of your orbit from 400 to 1,000 km. **Round It Out** gives you the other end to deal with. Want to skip straight to building a constellation? Try [Fill the Gaps](docs/User-Guide.md#fill-the-gaps).

In the sandbox you can [import real orbits](docs/User-Guide.md#place-a-satellite), fly by hand or [queue up to four burns](docs/Gallery.md#maneuvers). Drag a burn around your orbit and watch the path change. You plan the next burn on that new orbit.

I had the [rendezvous planner](docs/Gallery.md#rendezvous) catch a satellite 12,398 km away. Three burns later we were 136 m apart, moving at 0.14 m/s relative to each other.

## Flying 50

Each satellite keeps its own flight plan. When they drift apart, the sim works out who needs to move. [Fixing the spacing here](docs/Gallery.md#station-keeping) took 24 burns and just under 8 kg of fuel.

Now try firing all 50 at once in **Ground control**. How do you get the order to everybody in time?

You place the ground stations and decide how many radio channels each gets. A satellite can be right overhead and still be waiting in line. In [Last Window](docs/User-Guide.md#close-approaches) you get eight seconds of contact, two orders and one channel. Each order takes six seconds.

I [tried it at 18:00](docs/Gallery.md#ground-control). Only 49 fired. I reloaded the save and tried 18:02. All 50 fired, with 26 seconds to spare on the last upload.

## A bit about the physics

The same C++ solver previews your burns and flies them. At 2,500× speed a satellite can receive an order, fire its engine and shut it off again between frames.

To [check the math](docs/Technical.md#validation), I turned off drag and Earth's equatorial bulge and flew 100 laps of a circular orbit. I ended up 5.48 mm from where Kepler's equation put me.

## Run it

Grab the ZIP for your system from [Releases](https://github.com/Brprb08/orbital-control-simulator/releases). Under **Assets**, look for `-windows.zip`, `-linux.zip` or `-macos.zip`. GitHub's **Source code** ZIP is the Unity project.

Extract the whole ZIP and open **OrbitalControlSimulator**. You don't need Unity. Pick **Start sandbox**, **Missions** or **Start with tutorial**. **F11** toggles fullscreen.

I've tested the Windows build and tried Linux in WSL. The Mac build is untested and hasn't been notarized yet.

From source, open the project in Unity Hub, load `Assets/Scenes/OrbitSimulation.unity` and press **Play**. The project uses **Unity 6000.0.28f1**. I use a [separate build command](docs/Technical.md#desktop-builds) for the standalone players.
