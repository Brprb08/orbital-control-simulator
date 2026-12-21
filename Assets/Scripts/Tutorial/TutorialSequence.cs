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
            "<b>Zoom</b>   Scroll out until you can see Earth and the blue orbit together.",
            (RotateViewRMB, "Rotate the view"), (ZoomScroll, "Scroll to zoom")),

        new(View, "Change your point of view",
            "In Track Cam, pick another satellite from the list on the right.\n\n" +
            "<b>Earth Cam</b> centers the planet. You still control the same satellite.\n\n" +
            "<b>Satellite Cam</b> follows that satellite again.",
            (SwitchSatelliteTrack, "Change satellite"), (SwitchToEarthCam, "Use Earth Cam")),

        new(View, "Watch a lap",
            "Move the <b>Time Scale</b> slider to speed up the entire simulation. Press <b>R</b> to return to 1x.\n\n" +
            "On a circular orbit, speed stays nearly constant. On an ellipse, watch the craft speed up as it approaches Earth.",
            (ChangedTimeScale, "Adjust the time slider")),

        new(Orbit, "Read the blue line",
            "Select <b>Earth Cam</b> in Track Cam. If the orbit is hidden, choose <b>Show Trajectory</b>.\n\n" +
            "The line predicts where the satellite will go if you let it coast. The simulation keeps calculating its actual motion.",
            "Does the path look straight? Rotate the view. You may be looking at the orbit edge-on."),

        new(Orbit, "Find the high and low points",
            "Use <b>Show Apo/Peri</b> to see the markers.\n\n" +
            "<color=#66DFCB>Perigee</color> is the lowest altitude.\n<color=#FFCA68>Apogee</color> is the highest altitude.\n\n" +
            "The timers show when you reach each point. An escaping craft has no next apogee.",
            "On a circle, every point is equally high. Tiny changes can move the markers a long way."),

        new(Orbit, "Size, shape and tilt",
            "<b>Period</b> is the time for one lap. A larger semi-major axis means a longer lap.\n\n" +
            "<b>Eccentricity</b> describes shape. Zero means a circle.\n\n" +
            "<b>Inclination</b> measures tilt from the equator.",
            "Compare two satellites. Can you predict which takes longer to orbit Earth?"),

        new(Launch, "Explore in Free Cam",
            "Select <b>Free Cam</b> at the bottom right. Click outside any text field before moving.\n\n" +
            "<b>W A S D</b>   Move around\n<b>Space / Left Ctrl</b>   Rise or descend\n<b>Right mouse drag</b>   Look around\n\n" +
            "Use Track Cam to follow a satellite again.",
            (SwitchToFreeCam, "Free Cam"), (MoveFree, "Move with WASD"), (RotateViewRMBFree, "Look around")),

        new(Launch, "Set a starting position",
            "In Free Cam, cycle the placement mode to <b>Cartesian</b>. Try this low orbit example.\n\n" +
            "<color=#94DDF4>Position</color>   700,0,0\n<color=#94DDF4>Mass</color>        500 kg\n<color=#94DDF4>Radius</color>      2,2,2\n\n" +
            "One position unit is 10 km. This example starts 7,000 km from Earth's center.",
            (EnterPosition, "Position"), (EnterMass, "Mass"), (EnterRadius, "Radius")),

        new(Launch, "Give it sideways speed",
            "1. Select <b>Place Satellite</b> to preview the launch.\n\n" +
            "2. Choose <b>Circularize</b>. Compare the loop with <b>Raise Apogee</b>. Switch back to Circularize for a round orbit.\n\n" +
            "3. Select <b>Set Velocity</b> to launch the satellite into your sandbox.",
            (PlaceSatellite, "Place satellite"), (AddVelocity, "Stage speed"), (SetVelocity, "Launch")),

        new(Launch, "Other ways to launch",
            "<b>Kepler</b> starts from orbital elements. Try a semi-major axis of 7,000,000 m and eccentricity 0.\n\n" +
            "<b>TLE</b> takes two lines of orbital data.\n\n" +
            "<b>Constellation</b> places several satellites across one or more orbital planes.",
            "Watch the units. Kepler and constellation axes use meters. Cartesian position uses 10 km per unit."),

        new(Flight, "Check the engine",
            "In Track Cam, select <b>Open Engine Info</b>.\n\n" +
            "<b>Thrust</b> is force. The same engine accelerates a lighter craft faster.\n\n" +
            "<b>Available delta-v</b> tells you how much speed change the remaining fuel can provide.",
            (Engine, "Open Engine Info")),

        new(Flight, "Raise the far side",
            "Set the clock to <b>1x</b>. Resume if paused.\nSwitch to <b>Use Free Thrust</b> if needed.\n\n" +
            "Choose <b>Prograde</b> and let the craft align.\n" +
            "<b>Circle</b>   Burn anywhere.\n<b>Ellipse</b>   Burn near perigee to raise apogee.\n\n" +
            "Tap <b>Use Thrust</b> to change this orbit, or skip to keep it as it is.",
            (ApplyThrust, "Apply thrust")),

        new(Flight, "Choose a burn direction",
            "<b>Retrograde</b> slows you down. A short burn at apogee lowers perigee.\n\n" +
            "<b>Normal</b> and <b>Anti-Normal</b> tilt the orbital plane. Turning costs less delta-v where you move more slowly.",
            "Nadir points toward Earth. Zenith points away. Check that your new path clears Earth before committing."),

        new(Plan, "Preview before committing",
            "In Track Cam, select <b>Use Maneuver Nodes</b> if needed. Choose <b>Prograde</b> and click <b>Setup</b>.\n\n" +
            "Set <b>Node time</b> anywhere on a circle. On an ellipse, try near perigee.\n\n" +
            "Increase <b>Duration</b> slightly. Watch the predicted apogee change.",
            (ClickSetupForNode, "Create a preview")),

        new(Plan, "Fly a two-burn transfer",
            "<b>Place Node</b> queues the burn. It fires automatically when the clock reaches it.\n\n" +
            "Choose <b>Add Next Node</b>. Plan a second <b>Prograde</b> burn at the new apogee.\n\n" +
            "Raise perigee toward apogee to make the orbit round again. Check fuel before committing.",
            (PlaceManeuverNode, "Commit a node")),

        new(Meet, "Choose a target",
            "Track the craft you want to fly. Open <b>Rendezvous Mode</b> and select a different satellite as the target.\n\n" +
            "<b>Rendezvous</b> aims to match motion.\n\n" +
            "<b>Intercept</b> aims for contact. A collision can destroy a craft.",
            (Rendezvous, "Open rendezvous"), (Target, "Choose a target")),

        new(Meet, "Read the closest pass",
            "Check the gap and relative speed at closest approach. A fast pass can bring the ships close for only a moment.\n\n" +
            "<b>Safe rendezvous</b> aims to fly alongside the target. <b>Waypoint</b> lets you choose a direction and distance from it.",
            "A lower orbit takes less time per lap. Drop lower temporarily to catch a target ahead on the same orbit."),

        new(Meet, "Review the transfer",
            "Try <b>Balanced</b> and select <b>Build Plan</b>. Check arrival time, fuel cost and relative speed.\n\n" +
            "<b>Save fuel</b> favors economy.\n<b>Start sooner</b> favors earlier departures.\n<b>What Budget?</b> needs unlimited fuel.",
            "Start Plan commits the flight. Cancel Plan discards the plan. Cancel Target clears your selection."),

        new(Meet, "Practice in Missions",
            "Still in Rendezvous Mode? Select <b>Normal Mode</b> at the top left. Then open <b>Missions</b>.\n\n" +
            "Try <b>A Little Higher</b> on Easy. Follow it with <b>Round It Out</b> to practice circularizing.\n\n" +
            "Your sandbox waits while you fly. Use <b>Hint</b> or retry from the starting orbit.",
            "For a challenge, try Close Company. Stay near the target and match its speed for 30 seconds without thrust.")
    };
}
