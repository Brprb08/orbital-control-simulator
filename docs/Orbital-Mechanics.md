# Orbital mechanics

[Home](../README.md) · [Architecture](Architecture.md) · [Validation](Validation.md)

## How is the ISS at 414 km and 421 km at the same time?

This actually came up while comparing the sim with an online tracker. Here's one ISS position from the [import regression test](../Assets/Scripts/Core/Scenarios/Tests/GpImportTests.cs), twelve minutes after the element epoch.

| Same position, two questions | Result |
| --- | ---: |
| How far am I from Earth's center, minus 6,378.137 km? | 414.019 km |
| How high am I above the WGS84 ellipsoid? | 420.958 km |

The spacecraft didn't move between those calculations. Earth is about 21.4 km wider in **radius** at the equator than at the poles. At this latitude the difference works out to about 7 km.

**Altitude** follows the outward normal to the [WGS84 ellipsoid](../Assets/Scripts/Physics/Orbit/Wgs84.cs). That same geometry is used for station locations, local elevation and atmospheric height. The shape stays on in all four physics configurations.

**Apogee and perigee** describe the farthest and closest radial distances. The HUD subtracts the same equatorial radius from both, as do the orbit design fields and mission targets. Otherwise, a perfectly circular polar orbit could look like it needed a 21 km correction every quarter orbit. Hover over the readouts for the short version.

## A circle is a surprisingly awkward test case

For an instantaneous two-body fit, let $r$ be distance from the center, $v$ speed, and $\mu$ the gravitational parameter. For a bound ellipse,

$$
a = \left(\frac{2}{r}-\frac{v^2}{\mu}\right)^{-1}, \qquad
r_p=a(1-e), \qquad r_a=a(1+e).
$$

At zero eccentricity every point is equally far from the center. There's no unique place to put a perigee marker. Tiny state changes can swing the fitted direction around even while the numbers hardly change.

With J2 enabled, the satellite doesn't follow one fixed ellipse. For nearly circular cases the [trajectory renderer](../Assets/Scripts/Rendering/Trajectories/TrajectoryRenderer.cs) can look along the predicted coast for radial turning points. A change in sign of $\mathbf r\cdot\mathbf v$ brackets one. The high and low points of that coast can be less than half a revolution apart. When a direction can't be resolved, the UI can omit the markers.

## How J2 knows where the poles are

Unity's **Y axis** runs through the poles. The ratio $y/r$ is the sine of geocentric latitude. That's all the latitude information the J2 term needs. Rotating around Y leaves it unchanged, so there is no longitude lookup.

Writing $q=5(y/r)^2$ and $R$ for the equatorial radius, the gravitational acceleration in simulation axes is

$$
\mathbf a_g=-\frac{\mu}{r^3}\mathbf r+
\frac{3J_2\mu R^2}{2r^5}
\begin{bmatrix}
x(q-1)\\
y(q-3)\\
z(q-1)
\end{bmatrix}.
$$

The [constants](../Assets/Scripts/Physics/Orbit/PhysicsConstants.cs) use $J_2=0.00108262668$. Switch J2 off to drop the second term. The visual globe and altitude reference stay the same.

**Try it.** Set a circular orbit with a semi-major axis of 7,000,000 m and inclination of 97.87377°. Enable J2, disable drag and note the right ascension of the ascending node (RAAN). Advance one simulated day. Look for roughly a degree of eastward drift with a small wobble. Repeat with J2 off. The [test suite](Validation.md) compares the drift against the first-order rate.

A Sun-synchronous orbit uses that drift to keep a similar local solar time at the equator crossing. Inclination alone doesn't pick the crossing time. Use **Sun-synchronous** in placement to set the node for the chosen time. Even a dawn/dusk orbit needn't line up perfectly with the shadow boundary throughout the year.

## Drag and thrust

The atmosphere rotates with Earth. Drag opposes velocity **relative to the air**. In consistent SI units,

$$
\mathbf a_D=-\frac{\rho(h) C_D A}{2m}|\mathbf v_{rel}|\mathbf v_{rel},
\qquad \mathbf a_T=\frac{\mathbf F}{m}.
$$

Density comes from a fixed table through 1,000 km and tapers to zero by 1,100 km. The [atmosphere notes](../ATMOSPHERE_MODEL.md) cover interpolation and the acceleration cap. There is no space weather forecast here. For the same mass, increasing area increases the decay rate.

For finite propellant, mass flow during a burn is $F/(I_{sp}g_0)$. Gravity continues to act. A long burn centered around an apsis and a short burn starting there can produce different orbits even with similar delta-v.

## Where the imported orbit comes from

The [SGP4 port](../Assets/Scripts/Core/Data/Parsing/Sgp4/NOTICE.txt) uses WGS-72 to propagate the catalog elements to the sandbox UTC. The importer maps the TEME state into the simulator's equatorial axes. From placement onward the native solver flies that state under the sandbox settings. WGS84 supplies the altitude reference throughout.

The simulation has one central gravitating body. Satellites can collide, but don't pull on each other. The Sun supplies lighting and a time reference. There's no solar or lunar third-body gravity. Treat long-range agreement with a catalog tracker as a separate question from numerical accuracy.
