# Performance and time warp

[Home](../README.md) · [Solver](Architecture.md) · [Accuracy checks](Validation.md)

I capped the sandbox at 1,000 satellites. One thing I didn't expect was how much the answer to “how fast can it go?” depends on where I put them.

## Clock limits

| Satellites | Maximum warp | Simulated seconds per physics tick |
| ---: | ---: | ---: |
| 1–100 | 2,500× | 50 |
| 101–250 | 2,000× | 40 |
| 251–500 | 1,000× | 20 |
| 501–1,000 | 500× | 10 |

Adding satellites can pull the slider down. Removing them leaves your current speed alone. **R** returns to 1×. Manual thrust is limited to 30×, even with one satellite.

These are [clock limits](../Assets/Scripts/Core/Time/TimeController.cs). Achieved speed depends on the computer and scene. The integrator can take many steps inside one tick, especially during a burn or near a possible collision.

## A thousand satellites at 500×

Here are two runs from the same Windows Unity 6000.0.28f1 editor session. Both used 1,000 satellites on a 6,750 km radius inclined orbit with J2 and drag enabled. The test timed a call to the physics stepper for ten simulated seconds, after two warm-ups, and took the median of 51 calls.

| Distribution | Median physics tick |
| --- | ---: |
| Evenly spaced around a full ring | 1.49 ms |
| Packed along the same orbit, 2.5 km apart | 3.53 ms |

The second arrangement gives the collision checks more nearby pairs to consider. These timings exclude drawing, UI and editor overhead. They came from a local profiling harness and aren't a frame rate prediction.

## Ground stations

With 64 stations and 1,000 spacecraft there are 64,000 possible links. The original loop recomputed a station's location on the ellipsoid for each satellite. The [map](../Assets/Scripts/UI/Flight/GroundTrackPlot.cs) now keeps that location and shares a row of visibility results across station counts, lines and analysis. A fresh snapshot invalidates the rows.

On a repeatable set of directions (seed 42, 7,000 km radius, 150° full beam width and 5° minimum elevation), the median time for a full count fell from **4.47 ms to 2.77 ms** over 21 timed passes. All 64,000 individual decisions matched the uncached loop. This measures the count pass alone. It runs on a different schedule from physics.

## If the map feels slow

Start with the selected footprint and selected station links. Then turn on the heatmap, analysis and fleet overlays one at a time. If the slowdown follows a particular layer, measure that layer separately from flight. A 24-hour coverage forecast and a live satellite marker have very different jobs.
