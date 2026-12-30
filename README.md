# Orbital Control Simulator

Fly a satellite by hand, plan a rendezvous or run a whole constellation from the ground. Built in Unity for Windows, Linux and macOS.

I used to watch SpaceX launches for the booster landings. At some point I realized I had no idea what the payload was doing by then.

So I put a gray sphere in orbit around another gray sphere, and then never really stopped working on this.

[Demo](https://youtu.be/w0mEL8PJFN0) · [Download](https://github.com/Brprb08/orbital-control-simulator/releases) · [Controls](docs/User-Guide.md) · [Gallery](docs/Gallery.md) · [Technical notes](docs/Technical.md)

![A satellite above a sunlit bank of clouds at the edge of night](docs/screenshots/orbital-flight.png)

## Flying a satellite

In the sandbox you can fly by hand or plan up to four burns ahead. Drag a burn along the orbit to see how the timing changes your path. Warp to → Ignition −10 s skips ahead and returns to normal speed ten seconds before the engine fires. You can also start from a real satellite’s orbit by importing tracking data in TLE or GP format.

The first two of 26 missions cover raising an orbit. On Easy, A Little Higher starts you in a circular orbit 400 km above Earth. Firing the engine in the direction you’re moving raises the far side of the orbit. The goal is to get the highest point (apogee) up to 1,000 km. In Round It Out, you fire at apogee to raise the lowest point (perigee) and make the orbit circular. The planner can center a burn on either point.

For a rendezvous, you need to get close to another satellite and match its velocity. In one run the planner used three burns to close a 12,398 km gap. The satellites finished 136 m apart with a relative speed of 0.14 m/s.

## Burn timing across a constellation

Both runs started from the same save. Ten satellites shared each of five circular orbits. The goal was to raise all five orbits and keep each group of ten together. Each satellite sped up by 640 m/s.

| All 50 fire at once | Each fires as it crosses the equator heading north |
| --- | --- |
| ![Fifty different orbits around Earth](docs/screenshots/atlas-constellation.png) | ![The same 50 satellites sharing five orbits](docs/screenshots/atlas-northbound.png) |

When all 50 fired at once, they were at different points along their orbits. Each raised a different part of its orbit, producing 50 distinct paths.

The point where a satellite crosses the equator heading north is its ascending node. When each satellite waited until it reached that point to fire, all ten in each group raised the same side of their orbit. That left five elliptical orbits.

## Managing a constellation

You choose how many satellites go in each orbit and how far apart to space them. In Fill the Gaps on Normal, you have up to 12 satellites to cover at least 90% of the North Atlantic grid every hour for a day.

If one satellite takes a little longer to orbit Earth, it falls farther behind on each lap. The station keeping planner shows which satellites have drifted and works out how to move them back. In a separate test with 50 satellites, 24 burns used 7.893 kg of fuel to get every satellite within 0.001° of its assigned position.

## Ground control

In the sandbox, orders go straight onto the satellite’s flight plan. In Ground control, you place radio stations on Earth and choose how many channels each has. Each channel can send one order at a time while the satellite is in range.

It takes five seconds to send an order and one more for the satellite to confirm it got the message. For a timed burn, that confirmation has to arrive before ignition. The satellite can then fire even if it’s out of range.

In Last Window, two satellites are about to pass dangerously close to each other. You have about eight seconds of radio contact to tell one of them to move. A routine correction is already waiting on the only channel. You can hold the routine order so the course change goes through first.

In one test, 49 of 50 satellites got their orders in time to fire at 18:00 UTC. Moving the burn to 18:02 left 26 seconds between the last confirmation and ignition. All 50 fired.

## Atlantic Watch

In Atlantic Watch, 12 satellites photograph the North Atlantic. You have one spare satellite and three ground stations. Your job is to keep the map on Earth up to date. An image starts aging as soon as the satellite takes it, even if it’s still waiting for a free radio channel.

After 30 minutes the Goose Bay station goes offline. The map shows where the images are getting old. You can check what each satellite has stored and choose which one sends its images next.

## Physics and validation

At 2,500× speed, a 20 ms simulation step covers 50 seconds of flight. A satellite can finish receiving an order, fire its engine and shut it off between frames. The simulator splits the step at each of those events so the timing stays accurate.

Burn previews and live flight use the same double-precision C++ solver with adaptive Dormand–Prince 5(4) integration. One test tracked a satellite for 100 laps of a circular orbit with a 7,000 km radius. With atmospheric drag and Earth’s oblateness (J2) turned off, the final position was 5.48 mm from an independent solution of Kepler’s equation. The technical notes explain what this two-body test (`Accuracy_CircularLEO`) measures.

## Run it

Download the `-windows.zip`, `-linux.zip` or `-macos.zip` file under **Assets** on the Releases page. GitHub’s Source code ZIP contains the Unity project.

Extract the whole ZIP and open **OrbitalControlSimulator**. You don’t need Unity. The main menu has Start sandbox, Atlantic Watch, Missions and Start with tutorial. **F11** toggles fullscreen.

I've tested the Windows build and tried Linux in WSL. The Mac build is untested and hasn't been notarized yet.

To run from source, open the project in Unity Hub with Unity 6000.0.28f1, load `Assets/Scenes/OrbitSimulation.unity` and press **Play**. For standalone builds, see Desktop builds in the technical notes.
