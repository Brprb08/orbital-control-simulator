# Gallery

[README](../README.md) · [Controls](User-Guide.md) · [Technical notes](Technical.md)

## Rendezvous

![Sat1 firing its engine toward Sat2 above the blue horizon](screenshots/rendezvous-braking.png)

> Sat1 (left) and Sat2 (right) are 199 m apart. Closing speed is 51 m/s.

| 1.2 seconds of braking left | Arrival |
| --- | --- |
| ![Sat1 closing at 28.74 m/s at a separation of 161.52 m](screenshots/rendezvous-burn.png) | ![The flight computer confirms 143.9 m separation and 0.17 m/s relative speed](screenshots/rendezvous-arrival.png) |

> Final separation was 143.9 m and relative speed was 0.17 m/s. The limits were 200 m and 0.2 m/s.

<details>
<summary>Rendezvous from 12,398 km</summary>

![Three scheduled burns and the predicted closest approach to the target in Earth Cam](screenshots/rendezvous-approach.png)

> Three burns reduced separation from 12,398 km to 136 m. Relative speed at arrival was 0.14 m/s. Closest approach was predicted 19 minutes later.

</details>

## Maneuvers

![Two yellow orbits around Earth and a 15-second prograde burn centered on apogee](screenshots/maneuver-queue.png)

> The first burn starts in 20 seconds and lasts 16 seconds, raising apogee to 1,827 km. The draft 15-second burn at apogee would raise perigee from 780 to 1,793 km.

## Burn timing

| Simultaneous | Ascending node |
| --- | --- |
| ![Fifty ellipses with their high points spread around each plane](screenshots/atlas-constellation.png) | ![Five ellipses, each shared by ten satellites](screenshots/atlas-northbound.png) |

> Both runs used the same save and a 640 m/s prograde burn. After three hours, simultaneous burns produced 50 distinct orbits. Burns at each satellite’s ascending node produced five.

![Fleet activity with five rows of ten satellites, half verified and half waiting](screenshots/atlas-halfway.png)

> After 90 minutes, 25 satellites had completed their burns and 25 were waiting for their next ascending node.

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

## Atlantic Watch

![North Atlantic survey grid with the age of the selected observation and three spacecraft waiting to downlink](screenshots/atlantic-watch.png)

> Ground stations have current images for 124 of 128 cells. The selected image is 20 minutes and 47 seconds old.

## Ground control

![Ground Track with eight stations and the selected satellite's radio footprint in yellow](screenshots/atlas-ground-track.png)

> The yellow circle shows approximate radio coverage at 2,000 km altitude. The dashed line traces the satellite's recent path. The solid line shows its predicted path.

![Upload test showing 49 of 50 orders delivered before a 60-minute deadline](screenshots/atlas-upload-test.png)

> The 24-hour forecast showed contact with all 50 satellites. Only 49 could receive an order in the first hour.

| Burn at 18:00 UTC | Same save, burn at 18:02 UTC |
| --- | --- |
| ![49 verified burns and one expired upload for P03-02](screenshots/atlas-1800.png) | ![All 50 burns verified after moving ignition back two minutes](screenshots/atlas-1802.png) |

> GS07 received the acknowledgement from P03-02 at 18:01:34, 26 seconds before the 18:02 burn.

![Ground log with a live link to GS07 and an expired order for P03-02](screenshots/atlas-missed-upload.png)

> In the 18:00 run, P03-02 regained contact with GS07 after the order expired.

## Station keeping

| Before corrections | One orbit after the last correction |
| --- | --- |
| ![Two planes split into groups of five and two individual satellites off by one degree](screenshots/fleet-spacing.png) | ![All 50 slots within 0.001 degrees of their assigned spacing](screenshots/fleet-restored.png) |

> Correcting two split planes and two misplaced satellites required 24 burns and 7.893 kg of fuel. All 50 satellites finished within 0.001° of their assigned slots.

## Missions

![Switchback with the first burn scheduled and the second centered on apogee](screenshots/switchback.png)

> In **Switchback**, the scheduled burn brings apogee within 4 km of the 1,600 km target. The draft burn lowers perigee to 400 km. A 4° plane change remains.

## Earth at dusk

![Satellite over the Atlantic with city lights visible across Europe](screenshots/evening-pass.png)

> Earth’s night side uses a city lights texture.

Press **H** in flight to hide or restore the HUD. The three close-ups in this gallery and the README were framed with a separate capture camera in the simulator.
