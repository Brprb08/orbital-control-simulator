# Controls & reference

[README](../README.md) · [Gallery](Gallery.md) · [Technical notes](Technical.md)

## Flight controls

| Control | Action |
| --- | --- |
| Right-drag / mouse wheel | Rotate the camera / zoom |
| Fit orbit | Zoom to show the orbit and planned burns. Keeps the current camera angle |
| WASD / Space / Left Ctrl | Move in Free Cam / move up / move down |
| H | Hide or restore the HUD, orbit lines and markers. Esc also restores them |
| F | Open Fleet Operations |
| M | Toggle Ground Track |
| C | Show antenna cones for one satellite, the whole constellation or neither |
| R | Cancel event warp or return to 1× |
| F11 | Toggle fullscreen in the desktop build |
| Ctrl+S / Ctrl+Shift+S / Ctrl+O | Save / save a copy / open the library |

## Time and burns

You can plan and schedule burns while paused. Resume to fire the engine.

Warp to lists events for the satellite you’re tracking. The whole fleet moves during warp. The clock returns to 1× on arrival. Ignition, Closest pass and Arrival stop ten seconds early.

| Maneuvers → Plan burn | Action |
| --- | --- |
| Drag the marker | Change ignition time. Hold Shift for 10% drag speed or Ctrl for 1% |
| Scroll over the marker | Move the burn one second per wheel step |
| Center burn → Apogee / Perigee | Center the burn on the highest / lowest point of the orbit |
| Add next burn | Queue up to four burns. Wait starts when the previous burn ends |

Auto pointing takes over 20 seconds before ignition, earlier if the satellite needs more time to turn. You can’t change direction by hand until the burn ends. To take control sooner, cancel the plan before ignition.

## Fleet Operations

Click a name to inspect a satellite. Check the satellites you want to command or use Select constellation. If no boxes are checked, only the satellite you’re inspecting gets the order.

### Check constellation spacing

More tools → Station keeping → Preview corrections checks every satellite in the constellation, even those hidden by a filter. Review all planes lists the burns and fuel needed.

To fill an empty slot, open Slots, click the slot and choose Assign spare.

## Ground control

An order takes five seconds to send and one to confirm. If the link drops, the upload resumes on the next pass.

For timed burns, the station needs confirmation before ignition. The satellite can fire out of range.

| Fleet Operations | What to check |
| --- | --- |
| Ground log → Pending uploads | Why an order is waiting and when the station can reach the satellite again |
| Ground log → Missed uploads | Failed or expired orders |
| Activity → Operation history | Which satellites got the order and which ones fired |

## Saves

Save between burns. Loading pauses the clock and restores flight plans, unfinished uploads and survey data. To keep both satellites in view after loading, save with View Target on.
