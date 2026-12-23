# What I check before trusting a trajectory

[Home](../README.md) · [Physics](Orbital-Mechanics.md) · [Timings](Performance.md)

There are a few different ways for two orbits to “agree.” Two runs of the same integrator can land a millimeter apart and still both miss the real satellite. Here's what the tests actually compare.

## Replay a flight at different speeds

[FlightExecution_Accuracy.cs](../Assets/Tests/EditMode/GameplayTests/FlightExecution_Accuracy.cs) replays a four-burn flight from the same initial conditions at 1× through 2,500×. The short-burn case is especially useful because a single accelerated tick can contain an entire burn.

In a Windows Unity 6000.0.28f1 run, the **2,500× versus 1×** differences after **6,000 simulated seconds** in that case were

| Gravity | Position difference | Velocity difference |
| --- | ---: | ---: |
| Central gravity | 1.033 mm | 1.136 µm/s |
| Central gravity + J2 | 1.045 mm | 1.149 µm/s |

This checks timing and numerical consistency within one model. The 1× replay is the baseline. Neither run supplies an independent real-world measurement.

## Check the physics against another calculation

For a near-circular orbit the first-order secular nodal rate is

$$
\dot{\Omega}=-\frac{3}{2}J_2\sqrt{\frac{\mu}{a^3}}
\left(\frac{R}{a(1-e^2)}\right)^2\cos i.
$$

The sign flips across 90°. That's a handy check for a swapped axis or sign. The same run produced these rates in degrees per day.

| Inclination | Simulated | First-order estimate |
| ---: | ---: | ---: |
| 51.6° | −4.478586 | −4.469045 |
| 90° | 0.000000 | 0.000000 |
| 97.87377° | +0.989320 | +0.985626 |

Short-period variation and a secular estimate are different quantities. The test allows a small discrepancy.

## Compare a line on screen with the flight

In the GPU coast test the sampled position difference after 600 seconds was **5.19 m** with J2 off and **2.46 m** with J2 on. In separate full-period J2 tests the largest sampled differences were **134 m** for a circular orbit and **167 m** at eccentricity 0.6. These are examples from particular trajectories and hardware. Turning on J2 doesn't generally make the GPU more accurate.

## Regressions worth keeping

| Test source | What could go wrong |
| --- | --- |
| [GP imports](../Assets/Scripts/Core/Scenarios/Tests/GpImportTests.cs) | Two input formats give different states, or the ISS height silently goes back to a sphere. |
| [Geodesy](../Assets/Tests/EditMode/GameplayTests/FlightExecution_Geodesy.cs) | A 50-second step starts above the atmosphere and misses drag on entry. A removed station keeps its old links. |
| [Physics combinations](../Assets/Tests/EditMode/GameplayTests/FlightExecution_Models.cs) | A multi-node or rendezvous preview agrees only when a particular force is off. |
| [Batched flight](../Assets/Tests/EditMode/PhysicsTests/PhysicsBatchTests.cs) | A fast contact happens entirely between step endpoints. |
| [GPU trajectories](../Assets/Tests/EditMode/RenderingTests/TrajectoryGpuTests.cs) | A preview changes live state or uses a shortcut outside its valid cases. |

## Run the checks

Use **Test Runner → Edit Mode**. For automation, use an isolated copy containing `Assets`, `Packages` and `ProjectSettings`. Let Unity generate its own Library. Keep graphics enabled for GPU tests.

In PowerShell, from the root of that copy, with its editor closed, run

```powershell
$unity = 'C:\Program Files\Unity\Hub\Editor\6000.0.28f1\Editor\Unity.exe'
$project = (Get-Location).Path
$arguments = "-batchmode -projectPath `"$project`" -runTests -testPlatform EditMode " +
             "-testResults `"$project\results.xml`" -logFile `"$project\tests.log`""
$run = Start-Process -FilePath $unity -ArgumentList $arguments -WindowStyle Hidden -PassThru -Wait
$run.ExitCode
```

Read the skipped cases as well as the failures in `results.xml`. Use `tests.log` for import, compiler or plugin errors if no XML was written.
