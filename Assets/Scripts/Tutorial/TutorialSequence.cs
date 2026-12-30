using static RequirementType;

public static class TutorialSequence
{
    private const string View = "Cameras and time";
    private const string Orbit = "Reading an orbit";
    private const string Launch = "Launch a satellite";
    private const string Flight = "Thrust and fuel";
    private const string Plan = "Maneuver nodes";
    private const string Meet = "Rendezvous and missions";

    public static TutorialStep[] Default() => new TutorialStep[]
    {
        new(View, "Find your spacecraft",
            "Use <b>Track Cam</b> to follow a satellite.\n\n" +
            "<b>Rotate</b>   Hold the right mouse button and move the mouse.\n\n" +
            "<b>Zoom</b>   Scroll to move closer or farther away. <b>Fit orbit</b> brings the whole path into view.",
            (RotateViewRMB, "Rotate the view"), (ZoomScroll, "Scroll to zoom")),

        new(View, "Change your point of view",
            "Open <b>Satellite tools</b> on the right. Pick another craft under <b>Tracking</b>.\n\n" +
            "<b>Earth Cam</b> centers the planet. You still control the same satellite.\n\n" +
            "<b>Satellite Cam</b> follows that satellite again.",
            (SwitchSatelliteTrack, "Change satellite"), (SwitchToEarthCam, "Use Earth Cam")),

        new(View, "Watch a lap",
            "Move the <b>Time scale</b> slider to speed up the entire simulation. Press <b>R</b> to return to 1x.\n\n" +
            "On a circular orbit, speed stays nearly constant. On an ellipse, watch the craft speed up as it approaches Earth.",
            (ChangedTimeScale, "Adjust the time slider")),

        new(Orbit, "Read the blue line",
            "In <b>Satellite tools</b>, open <b>Orbit overlays</b>. Select <b>Hide Trajectory</b> to hide the blue line, then <b>Show Trajectory</b> to bring it back.\n\n" +
            "The line predicts your path while coasting. Hiding it leaves the orbit unchanged.",
            "Does the path look straight? Rotate the view. You may be looking at the orbit edge-on."),

        new(Orbit, "Find the high and low points",
            "In <b>Orbit overlays</b>, use <b>Show Apo/Peri</b> if the markers are hidden.\n\n" +
            "<color=#66DFCB>Perigee</color> is the lowest altitude.\n<color=#FFCA68>Apogee</color> is the highest altitude.\n\n" +
            "Click <b>Data</b> at the top until it reads <b>Detailed</b> to see both countdowns.",
            "On a circle, every point is equally high. Tiny changes can move the markers a long way."),

        new(Orbit, "Size, shape and tilt",
            "<b>Period</b> is the time for one lap. A larger semi-major axis means a longer lap.\n\n" +
            "<b>Eccentricity</b> describes shape. Zero means a circle.\n\n" +
            "<b>Inclination</b> measures tilt from the equator.",
            "Compare two satellites. Can you predict which takes longer to orbit Earth?"),

        new(Orbit, "See who can connect",
            "Press <b>M</b> to open Ground Track. Click an empty spot to add a station. Right-click it to remove it. Press <b>M</b> again to return.\n\n" +
            "Open <b>Satellite tools</b> and choose <b>Communications</b> to adjust beamwidth, station elevation and globe links.",
            "In flight, press C to cycle between a single antenna cone, constellation cones and off."),

        new(Launch, "Explore in Free Cam",
            "Select <b>Free Cam</b> at the bottom right. Click outside any text field before moving.\n\n" +
            "<b>W A S D</b>   Move around\n<b>Space / Left Ctrl</b>   Rise or descend\n<b>Right mouse drag</b>   Look around\n\n" +
            "Use Track Cam to follow a satellite again.",
            (SwitchToFreeCam, "Free Cam"), (MoveFree, "Move with WASD"), (RotateViewRMBFree, "Look around")),

        new(Launch, "Set a starting position",
            "In Free Cam, choose <b>Cartesian</b> from the placement dropdown. One position unit is 10 km.\n\n" +
            "<color=#94DDF4>Position</color>   700,0,0\n<color=#94DDF4>Dry mass</color>   500 kg\n<color=#94DDF4>Radii</color>          2,2,2\n\n" +
            "Leave <b>Fuel</b> blank for 100 kg. The 500 kg dry mass plus fuel gives a 600 kg launch mass.",
            (EnterPosition, "Position"), (EnterMass, "Mass"), (EnterRadius, "Radius")),

        new(Launch, "Give it sideways speed",
            "1. Select <b>Place Satellite</b> to preview the launch.\n\n" +
            "2. Choose <b>Circularize</b>. Compare the loop with <b>Raise Apogee</b>. Switch back to Circularize for a round orbit.\n\n" +
            "3. Select <b>Set Velocity</b> to launch or <b>Edit inputs</b> to change the starting position.",
            (PlaceSatellite, "Place satellite"), (AddVelocity, "Stage speed"), (SetVelocity, "Launch")),

        new(Launch, "Other ways to launch",
            "<b>Kepler</b> starts from orbital elements. Try a semi-major axis of 7,000,000 m and eccentricity 0.\n\n" +
            "<b>TLE / GP</b> accepts two TLE lines or a paste of named TLEs, GP CSV or JSON. Mass and fuel apply to each satellite.\n\n" +
            "<b>Constellation</b> places several satellites across one or more orbital planes.",
            "Kepler uses meters. In Constellation you can switch between meters and kilometers."),

        new(Launch, "Place a batch of satellites",
            "In <b>Free Cam</b>, use <b>Place Random Satellite</b> to add craft quickly.\n\n" +
            "<b>Click</b>   1 satellite\n<b>Shift + click</b>   10 satellites\n<b>Ctrl + click</b>   100 satellites",
            "Press F to search by name in Fleet Operations."),

        new(Flight, "Check the engine",
            "In Track Cam, open <b>Engine</b> at the bottom left. Turn off <b>Unlimited fuel</b> to spend fuel during burns.\n\n" +
            "<b>Thrust</b> is force. The same engine accelerates a lighter craft faster.\n\n" +
            "<b>Available delta-v</b> tells you how much speed change the remaining fuel can provide.",
            (Engine, "Open Engine")),

        new(Flight, "Raise the far side",
            "Set the clock to <b>1x</b>. Resume if paused.\nOpen <b>Attitude</b> at the bottom left.\n\n" +
            "Choose <b>Prograde</b> and let the craft align.\n" +
            "<b>Circle</b>   Burn anywhere.\n<b>Ellipse</b>   Burn near perigee to raise apogee.\n\n" +
            "Press <b>Hold to thrust</b> briefly. Skip this step to keep the orbit unchanged.",
            (ApplyThrust, "Apply thrust")),

        new(Flight, "Choose a burn direction",
            "<b>Retrograde</b> slows you down. A short burn at apogee lowers perigee.\n\n" +
            "<b>Normal</b> and <b>Anti-Normal</b> tilt the orbital plane. Turning costs less delta-v where you move more slowly.",
            "Nadir points toward Earth. Zenith points away. Check that your new path clears Earth before committing."),

        new(Plan, "Preview before committing",
            "In Track Cam, open <b>Maneuvers</b>. Choose <b>Prograde</b> and click <b>Plan burn</b>.\n\n" +
            "On a circular orbit you can burn anywhere. On an ellipse, try near perigee.\n\n" +
            "Increase <b>Duration</b> slightly. Watch the predicted apogee change.",
            (ClickSetupForNode, "Create a preview")),

        new(Plan, "Fine-tune the burn time",
            "Drag the draft marker along the orbit. Hold a key while dragging for finer control.\n\n" +
            "<b>Shift + drag</b>   10% speed\n<b>Ctrl + drag</b>   1% speed\n\n" +
            "Hover over the marker and scroll to nudge the time by one second per wheel step.",
            "Offset counts from when you opened the draft. Pause to enter an exact delay."),

        new(Plan, "Fly a two-burn transfer",
            "<b>Schedule burn</b> queues the maneuver. It fires automatically when the clock reaches it.\n\n" +
            "Choose <b>Add next burn</b>. <b>Wait</b> starts at the end of the first burn. Aim for the new apogee.\n\n" +
            "Raise perigee toward apogee to make the orbit round again. Check fuel before committing.",
            (PlaceManeuverNode, "Commit a node")),

        new(Meet, "Choose a target",
            "Track the craft you want to fly. Open <b>Rendezvous</b> at the bottom left and select a different satellite as the target.\n\n" +
            "<b>Rendezvous</b> aims to match motion.\n\n" +
            "<b>Intercept</b> aims for contact. A collision can destroy a craft.",
            (Rendezvous, "Open rendezvous"), (Target, "Choose a target")),

        new(Meet, "Read the closest pass",
            "Check the gap and relative speed at closest approach. A fast pass can bring the ships close for only a moment.\n\n" +
            "<b>Safe rendezvous</b> aims to fly alongside the target. <b>Waypoint</b> lets you choose a direction and distance from it.",
            "A lower orbit takes less time per lap. Drop lower temporarily to catch a target ahead on the same orbit."),

        new(Meet, "Review the transfer",
            "Open <b>Settings</b>, choose <b>Balanced</b> under Priority, then <b>Build Plan</b>. Compare arrival time, fuel and relative speed.\n\n" +
            "<b>Save fuel</b> favors economy.\n<b>Start sooner</b> favors earlier departures.\n<b>What Budget?</b> needs unlimited fuel.",
            "Start Plan commits the flight. Cancel Plan discards the plan. Cancel Target clears your selection."),

        new(Meet, "Practice in Missions",
            "Select <b>Rendezvous</b> again to close it. This cancels the current plan. Then open <b>Missions</b> at the top.\n\n" +
            "In <b>Orbital Basics</b>, try <b>A Little Higher</b> on Easy. Then try <b>Round It Out</b> to practice circularizing.\n\n" +
            "Your sandbox waits while you fly. Use <b>Hint</b> or retry from the starting orbit.",
            "In Close Company, coast near the target for 30 seconds without thrust.")
    };
}
