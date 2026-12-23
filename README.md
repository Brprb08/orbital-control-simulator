# Orbital Control Simulator

A real-time orbital mechanics sandbox built in Unity 6 with a native C++ flight model.

I used to watch SpaceX launches for the booster landings. At some point I realized I had no idea what the payload was doing by then.

So I put a gray sphere in orbit around another gray sphere. Things got a little out of hand.

![Six Atlas orbital planes crossing over Africa at the edge of daylight](docs/screenshots/atlas-over-africa.png)

[Watch the demo](https://youtu.be/w0mEL8PJFN0?si=0LpU4MF2ve1I8Ath) · [Run it locally](docs/Getting-Started.md) · [Full gallery](docs/Gallery.md) · [What's new](CHANGELOG.md)

You can fly a single satellite by hand, pull in a real orbit from TLE or GP data, or put 1,000 satellites up there and see how much of Earth you can cover.

When you schedule a 15-second burn, the engine actually fires for 15 simulated seconds. Gravity keeps acting, the spacecraft keeps moving, and if you only brought enough fuel for 12 seconds, well, you get 12.

## A few things to try

| [Plan a second burn](docs/User-Guide.md#plan-a-burn) | [Meet another satellite](docs/User-Guide.md#meet-another-satellite) |
| --- | --- |
| [![A second maneuver in draft with the predicted orbit in gold](docs/screenshots/maneuver-queue.png)](docs/screenshots/maneuver-queue.png) | [![Two-burn rendezvous plan for Kestrel and Relay](docs/screenshots/rendezvous.png)](docs/screenshots/rendezvous.png) |
| **[Find the next station pass](docs/User-Guide.md#will-a-station-see-it)** | **[Fly a mission](docs/User-Guide.md#missions)** |
| [![A ground track and five ground stations](docs/screenshots/ground-track.png)](docs/screenshots/ground-track.png) | [![A Little Higher with a nine-second prograde burn in preview](docs/screenshots/a-little-higher.png)](docs/screenshots/a-little-higher.png) |

New to orbits? Start with **Missions → A Little Higher** on Easy. Give it a short prograde burn and watch which side of the orbit moves the most. Then try **Round It Out**. There are 18 missions and a built-in tutorial if you get stuck.

## Run it

On **64-bit Windows**, open the project in Unity Hub with **Unity 6000.0.28f1**. Load `Assets/Scenes/OrbitSimulation.unity` and press **Play**. The compiled physics DLL is included.

[First flight](docs/Getting-Started.md) walks through placing a satellite, circularizing its orbit and raising it in two burns. The [sandbox guide](docs/User-Guide.md) covers imports, constellations, ground stations, missions and saves.

## Under the hood

- [Orbital mechanics](docs/Orbital-Mechanics.md) — Why the ISS can read 414 km in one tool and 421 km in another. Also J2, WGS84, atmospheric drag and SGP4.
- [Architecture](docs/Architecture.md) — How the adaptive Dormand–Prince solver, GPU previews and maneuver predictions fit together.
- [Performance](docs/Performance.md) — When you can run at 2,500× and what happens with 1,000 satellites at 500×.
- [Validation](docs/Validation.md) — How close a four-burn flight at 2,500× came to the same flight at 1×.

This is a single-central-body simulator for experimenting with orbits. Satellites can hit each other, but they don't pull on each other.

[Things I'd like to try next](docs/Roadmap.md) · [MIT license](LICENSE)
