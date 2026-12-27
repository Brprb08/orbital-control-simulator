# Orbital Control Simulator in flight

## One burn, fifty orbits

I started with five circular orbits, ten satellites on each. All 50 got the same instruction to add 640 m/s prograde. I ran it twice from the same save with J2 and drag off.

| Fire everybody at T+60 seconds | Wait for each northbound equator crossing |
| --- | --- |
| ![Fifty different ellipses after the simultaneous burn](screenshots/atlas-after.png) | ![The ten spacecraft in each plane now share an ellipse](screenshots/atlas-ascending.png) |

I paused both runs three hours in. Same view in Earth Cam, all 50 paths drawn in both.

If I'd just been looking at apogee and perigee I couldn't have told you which was which. Perigee was 4,112 km, apogee was 9,975 km and each satellite used 120.645 kg of fuel. What changed was **where the high point ended up**.

On the left the whole thing was over in a minute and 45 seconds. On the right the last engine shut off just shy of three hours in. Each satellite in a plane started its burn at the same place as the one before it.

<details>
<summary>What I started with</summary>

![Five circles before ignition, with ten satellites spaced evenly around each](screenshots/atlas-before.png)

The planes are inclined 26° and spaced 72° apart around the equator. Each spacecraft started with 520 kg dry mass, 180 kg of fuel and a 9,000 N engine with a specific impulse of 345 seconds. The burn lasted 45.35 seconds. The full setup is under **Command a constellation** in the user guide.

</details>

## Rendezvous

These two started 120° apart on the same circular orbit, 780 km up and inclined 51°. That's 12,398 km in a straight line. If I just left them there they'd still be 12,398 km apart tomorrow.

![Earth Cam showing the three scheduled burns, the target and the predicted closest pass](screenshots/rendezvous-approach.png)

There are two clocks here. **Arrival** on the left is when the sim checks the rendezvous. **Planned pass** on the right is the closest the two are expected to get. In this run that's 132.3 m, about 19 minutes after arrival.

Here's how the last ten minutes of the flight went.

| Time to arrival | Separation | Relative speed |
| --- | ---: | ---: |
| 10 minutes | 41.58 km | 61.05 m/s |
| 1 minute | 4.10 km | 73.70 m/s |
| 17 seconds | 931 m | 73.75 m/s |
| Arrival | 136 m | 0.14 m/s |

At 931 m I'd be tempted to call that close enough. Then you look at the last column. Without the last burn this would be a very short visit.

The planner came up with three burns over 22 hours and 26 minutes. Predicted and measured separation both came out to 135.96 m at arrival. The spacecraft doing the chasing used 30.72 kg of fuel.

## Waiting for a pass

For this one I brought the constellation down to 2,000 km and put eight ground stations around the world.

![The radio footprint over the Americas, with ground stations and satellite paths](screenshots/earth-view.png)

![The same network on the ground track with recent and predicted passes](screenshots/ground-track.png)

The dashed line is where the satellite's been. The solid one runs forward. Near the edge of the yellow circle I check the station itself. The footprint is approximate and each station can have its own minimum elevation.

I sent all 50 a 25 m/s prograde burn with the timing set to **Upon receipt**. At the time I sent it, 23 had a link. The first satellite in plane 1 could get the order in six seconds. The fourth one in the same plane had about ten minutes to wait.

![Eight burns verified, with other orders transmitting or waiting for a channel](screenshots/fleet-activity.png)

Eight finished, 42 still in the outbox. **Send** means the upload is underway. **Wait** can mean the satellite is out of range or the station's channels are busy.

### How often is anybody in range?

![Six hours of contact at the Virginia station, with gaps in orange](screenshots/coverage-analysis.png)

Different run, 12 satellites. Over the next six hours the Virginia station should have at least one of them in range 74.3% of the time. The longest gap is 16 minutes. The forecast assumes they keep coasting.

## Station keeping

Back to the original five circles. I moved the fourth satellite in plane 3 a degree ahead and the one below it a degree behind. In each of the first two planes I moved half the satellites.

![Station keeping flags two split planes and two individual offsets of one degree](screenshots/fleet-spacing.png)

The two red cells are easy. Nine satellites agree on the spacing and one doesn't. The top two rows are more annoying. If five agree with each other and the other five agree with each other, which five do you move?

The **Review all planes** calculation compares the alternatives. I went ahead and flew the corrections. Five satellites moved in each split plane, plus the two in red. Two burns apiece.

![All fifty slots read OK after the last transfer and a further orbit](screenshots/fleet-restored.png)

That's 24 burns and **7.893 kg of fuel across the whole fleet**. I let the last satellite go around once more after its second burn before taking this shot. All 50 were within 0.001° of their slots.

## Two burns by hand

![One 16-second burn is scheduled and a second 15-second burn is still a draft](screenshots/maneuver-queue.png)

The first burn is already on the schedule. I'm moving the second one around the new orbit. Its clock starts when the first engine burn ends. Another 15 seconds of thrust near the high point would bring the low point up by about 1,285 km.

### Switchback

![A draft burn predicts a 1,596 km apogee against the mission target of 1,600 km](screenshots/switchback.png)

The 8.6-second burn gets the high point close enough to the 1,600 km goal. I've still got to bring the low point down to 400 km and tilt the plane by 4°.

[README](../README.md) · [User guide](User-Guide.md)
