using static RequirementType;

public static class TutorialSequence
{
    private const string First = "First orbit";
    private const string Orbit = "Reading the orbit";
    private const string Plan = "Planning burns";
    private const string Meet = "Rendezvous";
    private const string Ground = "Ground control";
    private const string Launch = "Launch a satellite";

    public static TutorialStep[] Default() => new TutorialStep[]
    {
        new(First, "Raise the far side",
            "Point <b>Prograde</b> to speed up. At 1×, press <b>Hold to thrust</b> below. " +
            "Release when the high point of your orbit rises by <b>50 km</b>.",
            (ApplyThrust, "Raise apogee")),

        new(First, "Find another orbit",
            "Open <b>Satellite tools</b> on the right. Under <b>Tracking</b>, choose a different satellite.\n\n" +
            "Use <b>Earth Cam</b> to see the planet. Already there? Try <b>Satellite Cam</b> and come back.",
            (SwitchSatelliteTrack, "Change satellite"), (SwitchToEarthCam, "Use Earth Cam")),

        new(First, "Look along the path",
            "Select <b>Fit orbit</b>. Hold the right mouse button and rotate until the orbit looks like a straight line.\n\n" +
            "Scroll closer. Can you see how far the satellite sits above Earth?",
            (FitOrbit, "Fit orbit"), (RotateViewRMB, "Rotate"), (ZoomScroll, "Zoom")),

        new(First, "Race the clock",
            "Track <b>Elliptical</b> if available. Move the <b>Time scale</b> slider and watch the speed readout as the satellite drops toward Earth.\n\n" +
            "Press <b>R</b> to return to 1×.",
            (ChangedTimeScale, "Change time scale")),

        new(Orbit, "Where are you fastest?",
            "Track <b>Elliptical</b> or another oval orbit. Choose <b>Warp to</b> and visit <color=#87DCFF>perigee</color>, the low point.\n\n" +
            "Visit <color=#FFC570>apogee</color> on the same orbit. Which speed do you expect to be higher?",
            (VisitPerigee, "Perigee"), (VisitApogee, "Apogee")),

        new(Orbit, "Read the blue line",
            "In <b>Satellite tools</b>, open <b>Orbit overlays</b>. Toggle the trajectory and the high and low markers.\n\n" +
            "Cycle <b>Data</b> to Detailed for the countdown to each point.",
            (DetailedData, "Show detailed data")),

        new(Orbit, "Pick the faster lap",
            "Compare two satellites in Detailed view. A larger <b>semi-major axis</b> means a longer lap. Check the <b>period</b> to see how long.\n\n" +
            "<b>Inclination</b> measures tilt from the equator.",
            "Eccentricity measures shape. On a circle it’s zero and every point is equally high."),

        new(Plan, "Spend some fuel",
            "Open <b>Engine</b>. In a sandbox, switch off <b>Unlimited fuel</b> and check available Δv.\n\n" +
            "That’s your remaining budget for changing velocity.",
            (Engine, "Open Engine")),

        new(Plan, "Preview a burn",
            "Pause in <b>Track Cam</b>. Open <b>Maneuvers</b>, choose <b>Prograde</b> and select <b>Plan burn</b>.\n\n" +
            "Center it on <b>Perigee</b>. Increase the duration and watch the predicted apogee climb.",
            (ClickSetupForNode, "Create a preview")),

        new(Plan, "Move the burn",
            "Drag the marker along the orbit. What happens to the far side?\n\n" +
            "Hold <b>Shift</b> for fine movement or <b>Ctrl</b> for very small moves. Scroll over the marker to nudge it one second.",
            "Dragging releases the center. Choose Perigee again to snap back."),

        new(Plan, "Round it out",
            "Select <b>Schedule burn</b>, then <b>Add next burn</b>. Center the second prograde burn at <b>Apogee</b>.\n\n" +
            "Adjust its duration until the predicted high and low points match. Schedule it.",
            (PlaceManeuverNode, "Schedule a burn")),

        new(Plan, "Catch ignition",
            "Select <b>Warp to</b>, then <b>Ignition −10 s</b>. Watch the spacecraft turn and fire. Repeat for the next burn.\n\n" +
            "Check the new orbit against your preview.",
            "Try A Little Higher and Round It Out in Missions for a scored flight."),

        new(Meet, "Pick a partner",
            "Finish or remove earlier burns. Open <b>Rendezvous</b> and choose another satellite.\n\n" +
            "Use <b>View Target</b> to frame both spacecraft.",
            (Rendezvous, "Open Rendezvous"), (Target, "Choose target")),

        new(Meet, "Will you stay together?",
            "Check the range and relative speed at the next pass. Then switch the plot between <b>Range</b>, <b>Radial</b> and <b>Normal</b>.\n\n" +
            "How long will the ships stay close?",
            "A close pass at high relative speed is a flyby. Match velocity to stay nearby."),

        new(Meet, "Compare approaches",
            "Choose <b>Safe rendezvous</b> and <b>Build Plan</b>. Compare fuel and arrival time with a different priority under <b>Settings</b>.\n\n" +
            "<b>Start Plan</b> schedules the burns. You can review the plan without starting it.",
            (ReviewTransfer, "Preview an approach")),

        new(Ground, "Make radio contact",
            "In the sandbox, press <b>M</b> for Ground Track. Click an empty spot near a satellite to place a station.\n\n" +
            "Watch the contact window. Press <b>M</b> to return. Right-click a station to remove it.",
            (GroundStation, "Place a station")),

        new(Ground, "Bring an image home",
            "In <b>Ground Track</b>, choose <b>Survey</b>. Click near a station to center the grid and select <b>Start survey</b>.\n\n" +
            "Resume. Amber cells have images aboard. Green cells reached the ground.",
            (SurveyStarted, "Start survey"), (SurveyDelivered, "Receive image")),

        new(Ground, "Beat the deadline",
            "Return to flight with <b>M</b>. Open <b>Fleet Operations</b> with <b>F</b> and check the next station pass.\n\n" +
            "In Ground control, a station needs time to send an order before ignition.",
            "Try Last Window in Missions. Two orders compete for one radio channel."),

        new(Launch, "Find a launch site",
            "In the sandbox, select <b>Free Cam</b>. Hold the right mouse button to look around.\n\n" +
            "Fly with <b>W A S D</b>. Use <b>Space</b> to rise and <b>Left Ctrl</b> to descend.",
            (SwitchToFreeCam, "Free Cam"), (MoveFree, "Move"), (RotateViewRMBFree, "Look around")),

        new(Launch, "Build your satellite",
            "Choose <b>Cartesian</b>. Enter these values and leave Fuel blank for 100 kg.\n\n" +
            "Position <pos=48%><b>700,0,0</b>\nDry mass <pos=48%><b>500</b> kg\nRadii <pos=48%><b>2,2,2</b>",
            (EnterPosition, "Position"), (EnterMass, "Mass"), (EnterRadius, "Radii")),

        new(Launch, "Give it sideways speed",
            "Select <b>Place Satellite</b>, then <b>Circularize</b>. Compare the loop with <b>Raise Apogee</b>.\n\n" +
            "Choose your favorite path and click <b>Set Velocity</b> to launch.",
            (PlaceSatellite, "Place"), (AddVelocity, "Preview"), (SetVelocity, "Launch")),

        new(Launch, "Fill the sky",
            "Use <b>Kepler</b> for orbital elements in meters or <b>TLE / GP</b> to import tracking data.\n\n" +
            "Try <b>Constellation</b> to spread satellites across several orbital planes.",
            "Place Random Satellite adds one craft. Hold Shift for 10 or Ctrl for 100.")
    };
}
