# Orbital Control Simulator in flight

[README](../README.md) · [Fleet burns](#one-burn-fifty-orbits) · [Ground control](#waiting-for-a-pass) · [Station keeping](#station-keeping) · [Single spacecraft](#single-spacecraft)

## One burn, fifty orbits

These 50 satellites started out on five circular paths, ten satellites to a path. They all fired their engines at the same time to pick up another 640 m/s.

| Before ignition | After cutoff |
| --- | --- |
| ![Ten satellites share each of five circular orbits](screenshots/atlas-before.png) | ![The high points of the new orbits spread out around Earth](screenshots/atlas-after.png) |

The lowest point of the orbit I was tracking stayed about 4,112 km above Earth. The high point went up to 9,975 km. The others did much the same thing, each starting from a different spot.

### Maneuver preview

I set up the burn again in the fleet editor and changed just the timing.

| Simultaneous | Ascending node |
| --- | --- |
| ![All 50 predicted paths after a shared ignition](screenshots/fleet-nodes.png) | ![Five predicted paths when each satellite waits for its northbound equator crossing](screenshots/fleet-nodes-ascending.png) |

On the left the editor draws every predicted orbit. On the right each satellite waits until it crosses the equator heading north. The editor shows one example per plane here. All 50 satellites still get their own burn times and predictions.

[Try both burns from the same save](User-Guide.md#try-a-fleet-burn)

## Waiting for a pass

For this run I brought the constellation down to 2,000 km and used eight ground stations. The blue cone shows the area the satellite can reach by radio.

![Radio footprint over the Americas with the station sites marked on Earth](screenshots/earth-view.png)

### Sending one order to 50 satellites

![Fleet overview with 23 satellites linked and 27 offline](screenshots/fleet-overview.png)

Take the first and fourth rows. **P01-01** is the first satellite in plane 1. It has a link to **GS02**, ground station 2. **P01-04** is in the same plane, out of range of every station at the moment.

![The first order can arrive in six seconds while the fourth has to wait just over ten minutes](screenshots/fleet-review.png)

I chose **Upon receipt** and queued the same 25 m/s burn for everybody. The first satellite needs six seconds to get the command. The fourth should get it in about ten minutes. Even two satellites already in range can get different start times if a station runs out of channels.

![Operation history with eight verified burns and 42 orders still in the outbox](screenshots/fleet-activity.png)

Eight have finished. The first satellite delivered the full 25 m/s. The cells marked **Send** are still receiving data. Those marked **Wait** need a link or a free channel.

### Ground track and coverage

![The selected satellite's recent and predicted ground track through a network of eight stations](screenshots/ground-track.png)

The dashed line is the previous track and the solid one runs forward. Near the edge of the yellow circle it's worth checking the station itself. The footprint is approximate, and each station can have its own minimum elevation.

![Six-hour contact forecast for a smaller constellation with gaps marked in orange](screenshots/coverage-analysis.png)

Here's a smaller group of 12. The six-hour forecast gives the Virginia station a link to at least one of them about 74% of the time. Its longest gap is 16 minutes. The forecast assumes the satellites keep coasting.

[Set up a network and compare layouts](User-Guide.md#compare-station-layouts)

## Station keeping

For this test I moved half the satellites in each of the first two planes. In planes 3 and 4 I moved just one satellite each.

![A five-plane grid with two rows marked Check and two individual offsets of one degree](screenshots/fleet-spacing.png)

The fourth satellite in plane 3 is a degree ahead. The one below it is a degree behind. The top two rows say **Check** because either half of each plane could be used as the reference. There's no majority to go by.

![Review of 24 proposed burns for 12 satellites across four planes](screenshots/fleet-corrections.png)

**Review all planes** found a way to move five satellites in each of the split planes, plus the two individual corrections. That's 12 satellites, two burns each. The 4.891 kg of fuel at the top is for the whole job.

[Review spacing and follow a correction](User-Guide.md#check-constellation-spacing)

## Single spacecraft

### Two burns

![The first burn is scheduled and the next 15 seconds of thrust are still a draft](screenshots/maneuver-queue.png)

The first burn takes 16 seconds. The clock on the second node starts when the first engine burn ends. With another 15 seconds of thrust near the top of the new orbit, the low point comes up by about 1,285 km.

### Rendezvous

![Two burns bring the selected spacecraft alongside another member of its plane](screenshots/rendezvous.png)

These two start more than 12,000 km apart on the same circular orbit. There's very little difference between the lines at this scale, but almost two days on a slightly different orbit gives them time to come together. The predicted separation is 109 m with a relative speed of 0.11 m/s.

### Switchback

![A maneuver draft alongside the target orbit in the Switchback mission](screenshots/switchback.png)

An 8.6-second burn puts the high point at 1,596 km, close enough for the 1,600 km goal. That still leaves the low point to bring down to 400 km and the plane to tilt by 4°.

### Orbit editor

| A satellite from the default simulation | Editing a different satellite by hand |
| --- | --- |
| ![An elliptical orbit ranging from about 7,000 to 20,000 km in altitude](screenshots/elliptical-earth.png) | ![The orbit editor compares a circular orbit in blue with a proposed ellipse in gold](screenshots/edit-orbit.png) |

**Edit Orbit** is how I set up a particular starting point quickly. To fly the change and see what it costs in fuel, use the [maneuver editor](User-Guide.md#plan-a-burn).
