# Things I'd like to try

[Home](../README.md) · [What's already in the sim](../CHANGELOG.md)

These are questions, in roughly the order I'd want to answer them. There's no release schedule attached.

## Can I trust the display?

- **Mean and osculating elements.** A near-circular orbit with J2 can look like it's changing shape constantly. I'd like to put the short-period wiggle and the slow trend side by side, with the averaging interval visible.
- **Coverage boundaries.** Compare the circular footprint approximation with direct beam intersections on WGS84, especially near the poles. Measure how far the edge moves and what that costs with a full constellation.

## Where does a frame go?

- Profile the map, dropdowns, line rendering and GPU readback separately while running a large fleet. Track slow frames as well as the median.
- Repeat the [ring and convoy comparison](Performance.md) with active burns and the map open. That's closer to how I'd actually use the sandbox.

## Which extra forces are worth it?

J3 and J4, solar and lunar gravity, and solar radiation pressure are candidates. Before adding any of them I'd like a reference case where you can see what the effect changes, a way to validate it, and a measurement of what it costs in both flight and prediction.
