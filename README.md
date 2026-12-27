# Orbital Control Simulator

Fly a satellite by hand, plan a rendezvous or run a whole constellation from the ground. Built in Unity 6 with a native C++ flight model for 64-bit Windows.

I used to watch SpaceX launches for the booster landings. At some point I realized I had no idea what the payload was doing by then.

So I put a gray sphere in orbit around another gray sphere, and then never really stopped working on this.

[Watch the demo](https://youtu.be/w0mEL8PJFN0) · [Gallery](docs/Gallery.md) · [User guide](docs/User-Guide.md) · [Technical notes](docs/Technical.md)

![Fifty satellites in five orbital planes after a simultaneous prograde burn](docs/screenshots/atlas-constellation.png)

I told all 50 satellites in that screenshot to fire their engines at the same time. Everybody got the same 640 m/s prograde burn.

There were only five circles to start with. Ten satellites on each, evenly spaced. A prograde burn raises the opposite side of the orbit. Trouble is, everybody's got a different idea of where the opposite side is.

I loaded the same save and changed one setting, **Burn timing → Ascending node**. Now each satellite waits until it crosses the equator heading north. It took almost three hours to get everybody through the burn and I was back to looking at five orbits. Ellipses this time.

## Flying it

You can put a satellite in orbit by hand, import tracking data (TLE or GP), or just grab one that's already there. Point it prograde and lean on the throttle for a bit. It's pretty easy to raise your apogee. Getting the other end of the orbit where you wanted it is usually where I start planning things out.

You can queue up to four burns. Place the first one and the sim gives you the orbit you'll be on when the engine shuts off. That's where you plan the next one.

I had the rendezvous planner work out how to catch another satellite 12,398 km away. Three burns later they were 136 m apart with a relative speed of 0.14 m/s.

With a constellation you can move one satellite, have the others match its new orbit, or leave the whole thing running for a while and see who's drifting out of place. The station keeping tools work out what it'll cost to put them back and how far off they'll be if you do nothing.

In **Ground control** there's a problem with my original instruction to fire all 50 engines at once. How do I get the order to all 50 satellites in time?

![Ground Track showing the selected satellite over South America, its radio footprint and the eight ground stations](docs/screenshots/ground-track.png)

The yellow circle is roughly where that satellite can reach by radio. The solid line is where it's headed next. You can put stations around the world and give each one a limited number of channels. Sometimes the satellite's right overhead and it's still waiting in line.

## Run it

You'll need **64-bit Windows** and **Unity 6000.0.28f1**. The compiled C++ physics DLL is included.

1. Clone or download the project and open it in Unity Hub.
2. Open `Assets/Scenes/OrbitSimulation.unity` and press **Play**.

I'd start with **Missions → A Little Higher** on Easy, then **Round It Out**. There are 18 missions and a tutorial. **Default simulation** drops you straight into the sandbox. The fleet setup above is under **Command a constellation** in the user guide.

## A bit about the physics

At 2,500× time warp, the sim gets through 50 seconds of flight in one physics tick. That's enough time for a satellite to finish receiving an order, fire its engine and shut it off again. You might never see the engine on.

C# keeps track of when all that happens. The C++ solver takes adaptive steps in double precision, accounting for the fuel each engine burns along the way. You can switch J2 and atmospheric drag on and off independently.

One check I run is to turn both off, fly a circular orbit 100 times and see how far I end up from a separate solution to Kepler's equation. On a 7,000 km radius orbit the difference at the end was about 5.5 mm. That's a check on the integrator. Predicting where a real satellite will be a week from now is a whole other problem.
