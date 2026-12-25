# Orbital Control Simulator in flight

[README](../README.md) · [Fleet commands](User-Guide.md#command-a-constellation) · [Ground control](#waiting-for-a-pass) · [Single spacecraft](#single-spacecraft)

## One burn, fifty orbits

I called this group of 50 satellites **Atlas**. They started out on five circular paths, ten satellites to a path. All 50 fired their engines at once to speed up by 640 meters per second.

| Before the engines fired | After they shut off |
| --- | --- |
| ![Five circular orbits around Earth, each shared by ten satellites](screenshots/atlas-before.png) | ![Fifty oval orbits with their high points spread around Earth](screenshots/atlas-after.png) |

Each burn raised the opposite side of the satellite’s orbit. Since the satellites were spread out when they fired, the high points ended up in different places.

For the satellite I was tracking, the lowest point of the orbit (perigee) stayed about 4,112 km above Earth. The highest point (apogee) rose to 9,975 km.

### Maneuver preview

![A gold line shows the predicted orbit of one satellite while the editor lists the burn settings for all 50](screenshots/fleet-nodes.png)

The gold line shows where one satellite would go after the burn. The duration setting applies to all 50 satellites in the selection.

[Fleet maneuvers](User-Guide.md#try-a-fleet-burn) · [Burn timing](User-Guide.md#choose-where-to-burn)

## Waiting for a pass

For this run I put the satellites in a lower orbit, about 2,000 km up. Eight radio stations on the ground send them commands. A satellite has to come within range of a station to receive one.

![A blue cone connects the tracked satellite to its coverage area over the Americas](screenshots/earth-view.png)

### Fleet overview

![The first ten satellites, with fuel levels and a station number or Offline beside each one](screenshots/fleet-overview.png)

The five paths around Earth are tilted in different directions. Each lies in its own orbital plane. **Atlas P01-01** is the first satellite in plane 1. A few rows down, **P01-04** is the fourth satellite in that same plane.

At the start, 23 of the 50 satellites had a radio link. In the Contact column, **GS02** means ground station 2. An **Offline** satellite can still carry out commands it already received.

### Upload timing

![The same engine command has different start times depending on when each satellite can receive it](screenshots/fleet-review.png)

I chose **Upon receipt**, so each satellite could start its burn as soon as it got the command. The first satellite already had a link to ground station 2 and fired after the six-second upload. The fourth satellite’s next pass was still about ten minutes away.

### Command history

![A grid shows which satellites are waiting, receiving a command, firing or finished](screenshots/fleet-activity.png)

A few seconds in, 15 satellites had completed the burn as planned and five were still firing. The other 30 commands were still in the outbox.

### Ground track

![Map of the selected satellite’s path over Earth and the eight ground stations](screenshots/ground-track.png)

The dashed line shows where the satellite has been. The solid line shows where it’s headed. The yellow circle marks the area on the ground it can reach by radio.

[Ground station layouts and coverage forecasts](User-Guide.md#compare-station-layouts)

## Single spacecraft

### Two burns

![The maneuver editor showing the predicted orbit after each of two engine burns](screenshots/maneuver-queue.png)

**Kestrel** is the name I used for a single satellite. Its first burn is set for 25 seconds. With the second one at 28 seconds, its altitude would range from about 3,796 to 4,406 km.

## More flights from earlier builds

### Elliptical orbit

![An oval orbit around Earth with the lowest and highest altitudes listed below](screenshots/elliptical-earth.png)

Earth sits off center in an elliptical orbit. The satellite moves fastest when it’s closest to Earth and slowest when it’s farthest away.

### Edit orbit

![The orbit editor compares the current path in blue with a proposed path in gold](screenshots/edit-orbit.png)

The proposed orbit is larger, and its angle to the equator drops from 53.1° to 37°.

### Rendezvous

![Two planned burns bring one satellite close to another](screenshots/rendezvous.png)

The goal is to get close to a second satellite and match its speed and direction. The planner estimates how far apart the two will be and how fast they’ll be moving relative to each other.

### Switchback

![Two target orbits and a preview of a 13-second burn in the Switchback mission](screenshots/switchback.png)

In this mission, the 13-second burn gets the high point close to the 1,600 km target. The remaining goals are to lower the other end of the orbit to 400 km and change its tilt by 4°.

### Coverage over six hours

![Map of overlapping radio coverage beside a six-hour forecast for ground station 5](screenshots/coverage-analysis.png)

The map shows how many satellites are in range at each location. The orange sections in the forecast show when ground station 5 loses contact.
