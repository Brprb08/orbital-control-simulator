# Gallery

[README](../README.md) · [User guide](User-Guide.md) · [Technical notes](Technical.md)

[Burn timing](#burn-timing) · [Maneuvers](#maneuvers) · [Rendezvous](#rendezvous) · [Ground control](#ground-control) · [Station keeping](#station-keeping) · [Missions](#missions)

## Burn timing

| Simultaneous | Ascending node |
| --- | --- |
| ![Fifty ellipses with their high points spread around each plane](screenshots/atlas-constellation.png) | ![Five ellipses, each shared by ten satellites](screenshots/atlas-northbound.png) |

> Same save, same 640 m/s prograde burn. Three hours in, firing all at once gave 50 distinct orbits. Firing at each satellite’s ascending node gave five.

![Fleet activity with five rows of ten satellites, half verified and half waiting](screenshots/atlas-halfway.png)

> 90 minutes into the second run. 25 burns complete, 25 scheduled for the next ascending node.

<details>
<summary>Setup for the two runs</summary>

In Sandbox, turn off **J2 perturbation** and **Atmospheric drag** under **Simulation → Physics**. In **Free Cam**, select **Constellation**.

| Setting | Value |
| --- | --- |
| Planes / satellites per plane | 5 / 10 |
| Dry mass / fuel per satellite | 520 kg / 180 kg |
| Semi-major axis / eccentricity | `10490137` m / 0 |
| Inclination / RAAN spread / Walker phase | 26° / 360° / 1 |
| Starting RAAN / argument of perigee / anomaly offset | 0° / 0° / 12° |

After placement, track a satellite, press **F** and choose **Select constellation**. Under **Choose command → Configure propulsion**, set thrust to 9,000 N, specific impulse to 345 s and the multiplier to 1×. Confirm and choose **More tools → Batch fuel → Use finite fuel**.

Save before scheduling the burn. Under **Choose command → Schedule maneuver → Prograde**, use 640 m/s and **Simultaneous** with a 60-second delay. Reload the save for the second run and change **Burn timing** to **Ascending node**.

</details>

## Maneuvers

![Maneuver editor showing a scheduled 16-second burn and a second node near apogee](screenshots/maneuver-queue.png)

> The 16-second burn is scheduled. The second burn is a draft that would raise perigee by about 1,285 km.

## Rendezvous

![Three scheduled burns and the predicted closest approach to the target in Earth Cam](screenshots/rendezvous-approach.png)

> Three burns took the separation from 12,398 km to 136 m at arrival. Relative speed was 0.14 m/s. The closest pass was predicted 19 minutes later.

## Ground control

![Ground Track with eight stations and the selected satellite's radio footprint in yellow](screenshots/atlas-ground-track.png)

> The yellow circle shows approximate radio coverage at 2,000 km altitude. The dashed line traces the satellite's recent path. The solid line shows its predicted path.

![Upload test showing 49 of 50 orders delivered before a 60-minute deadline](screenshots/atlas-upload-test.png)

> The 24-hour forecast showed contact with all 50 satellites. Only 49 could receive an order in the first hour.

| Burn at 18:00 UTC | Same save, burn at 18:02 UTC |
| --- | --- |
| ![49 verified burns and one expired upload for P03-02](screenshots/atlas-1800.png) | ![All 50 burns verified after moving ignition back two minutes](screenshots/atlas-1802.png) |

> In the second run, GS07 received the acknowledgement from P03-02 at 18:01:34. That left 26 seconds before ignition.

![Ground log with a live link to GS07 and an expired order for P03-02](screenshots/atlas-missed-upload.png)

> Back in the first run, P03-02 has a link to GS07 now. The order expired at 18:00.

## Station keeping

| Before corrections | One orbit after the last correction |
| --- | --- |
| ![Two planes split into groups of five and two individual satellites off by one degree](screenshots/fleet-spacing.png) | ![All 50 slots within 0.001 degrees of their assigned spacing](screenshots/fleet-restored.png) |

> Two split planes and two misplaced satellites. It took 24 burns and 7.893 kg of fuel to bring all 50 back within 0.001° of their slots.

## Missions

![Switchback mission with a planned burn and three orbital targets](screenshots/switchback.png)

> **Switchback** calls for a 1,600 km apogee, a 400 km perigee and a 4° plane change. The planned burn gets apogee within 4 km.
