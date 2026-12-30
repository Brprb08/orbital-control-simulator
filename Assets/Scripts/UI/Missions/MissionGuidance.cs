using Objective = MissionDefinition.Objective;
using Difficulty = MissionDefinition.Difficulty;

internal static class MissionGuidance
{
    internal const string InnerColor = "#48EBD8";
    internal const string OuterColor = "#FFC166";
    internal const string SingleColor = "#67D5F0";

    // Shown before difficulty is chosen. Keep these true for all three starting orbits.
    public static string ShortGoal(this MissionDefinition mission) => mission.Task switch
    {
        Objective.Apogee => "Raise the high point to 1,000 km.",
        Objective.Circularize => "Bring the low point up to 1,000 km.",
        Objective.Descend => "Drop into a circular orbit at 400 km.",
        Objective.Trim => "Lower apogee while keeping perigee at 400 km.",
        Objective.Reshape => "Bring both ends of the orbit closer together.",
        Objective.Widen => "Raise one end of the orbit and lower the other.",
        Objective.Climb => "Climb to 1,000 km and circularize.",
        Objective.Period => "Make each lap take 100 minutes.",
        Objective.Tilt => "Tilt the orbit 3° from the equator.",
        Objective.Recovery => "Rescue a spacecraft before it drops below 250 km.",
        Objective.LongExposure => "Match a 105-minute orbit and its shape.",
        Objective.InclinedArrival => "Descend into Relay’s tilted orbit.",
        Objective.TimedOrbit => "Fly a nearly circular orbit in 95 minutes.",
        Objective.Realign => "Move into an equatorial orbit at 600–800 km.",
        Objective.Transfer => "Move into an 800 × 1,200 km orbit.",
        Objective.Shape => "Reach an eccentricity of 0.05.",
        Objective.Switchback => "Widen the orbit and tilt it 4°.",
        Objective.Phase => "Meet Relay on the same orbit.",
        Objective.Pursuit => "Catch Relay in a higher orbit.",
        Objective.DropIn => "Descend to meet Relay at 700 km.",
        Objective.Crossing => "Match Relay’s orbit from a tilted approach.",
        Objective.FillTheGaps => "Keep the North Atlantic covered for a day.",
        Objective.DeadAir => "Keep the fleet in reach after a station goes dark.",
        Objective.CloseCall => "Steer clear of an incoming satellite.",
        Objective.KnockOnEffect => "Avoid Relay and keep the Atlantic covered.",
        Objective.LastWindow => "Send the burn before you lose contact.",
        _ => throw new System.ArgumentOutOfRangeException(nameof(mission))
    };

    internal static string ShapeGoal(this MissionDefinition mission) =>
        mission.TargetEccentricity == 0 ? $"≤ {mission.ShapeTolerance}"
            : $"{mission.TargetEccentricity} ± {mission.ShapeTolerance}";

    public static string ObjectiveText(this MissionDefinition mission)
    {
        if (mission.IsEncounter)
        {
            string distance = $"Keep <color={SingleColor}>{mission.Target:N0} m</color> clear of Relay. Use at most {mission.AvoidanceBudget} m/s.";
            return distance + (mission.Task switch
            {
                Objective.KnockOnEffect => $" Cover {mission.CoverageTarget}% of the North Atlantic grid in one hour.",
                Objective.LastWindow => " Get your burn acknowledged before the station loses contact.",
                _ => " Fly through the crossing and check the actual closest pass."
            });
        }
        if (mission.Task == Objective.DeadAir)
            return $"Cover <color={SingleColor}>{mission.Target}%</color> every hour for 24 hours. Reach every satellite within 90 minutes of losing Yakutsk.";
        if (mission.IsCoverage)
            return $"Reach <color={SingleColor}>{mission.Target}%</color> of the North Atlantic grid every hour for 24 hours. Each satellite needs ground contact in the first 90 minutes.";
        if (mission.IsRendezvous)
            return $"Hold within <color={OuterColor}>{mission.Tolerance} km</color> of Relay at ≤ {mission.SpeedLimit} m/s relative speed for {MissionDefinition.HoldSeconds} s. Coast with perigee ≥ 250 km. Avoid contact.";
        if (mission.HasPlaneGoal)
            return $"Reach <color={InnerColor}>Pe {mission.LowTarget}</color> × <color={OuterColor}>Ap {mission.Target} km</color> (±{mission.Tolerance} km) and {mission.TargetTilt}° inclination (±{mission.TiltTolerance}°). Finish with thrust off.";
        if (mission.ChecksShape)
            return $"Reach a <color={SingleColor}>{mission.MetricTarget / 60}-minute period ({mission.MetricTarget:N0} ± {mission.Tolerance} s)</color> with eccentricity {mission.ShapeGoal()}. Finish with thrust off.";
        if (mission.Task == Objective.Recovery)
            return $"Stay above 250 km. Raise perigee to <color={InnerColor}>500 km</color> and keep apogee at <color={OuterColor}>1,100 km</color> (both ±{mission.Tolerance} km). Finish with thrust off.";
        if (mission.Task == Objective.Apogee)
            return $"Raise apogee (the high point) to <color={SingleColor}>{mission.Target:N0} ± {mission.Tolerance} km</color>. Keep perigee (the low point) at or above 250 km. Finish with thrust off.";
        string goal = mission.Task switch
        {
            Objective.Period => $"Set the period to {mission.MetricTarget / 60} minutes ({mission.MetricTarget:N0} ± {mission.Tolerance} s)",
            Objective.Tilt => $"Reach {mission.MetricTarget} ± {mission.Tolerance}° inclination from the equator",
            Objective.Shape => $"Reach an eccentricity of {mission.MetricTarget} ± {mission.Tolerance}",
            _ when mission.Elliptical => $"Match dashed rings. <color={InnerColor}>Inner • perigee {mission.LowTarget} km</color>, <color={OuterColor}>outer • apogee {mission.Target:N0} km</color>, each ±{mission.Tolerance} km",
            _ => $"Bring both the high and low points to the dashed ring at {mission.Target:N0} ± {mission.Tolerance} km"
        };
        string floor = mission.CheckPerigee ? "" : " Keep perigee at or above 250 km.";
        return $"<color={SingleColor}>{goal}.</color>{floor} Finish with thrust off.";
    }

    public static string Briefing(this MissionDefinition definition) => (definition.Task, definition.Level) switch
    {
        (Objective.Circularize, Difficulty.Easy) => "Start at apogee. Burn prograde to lift the low side of the orbit until the whole path follows the cyan ring.",
        (Objective.Circularize, Difficulty.Normal) => "You are approaching the high point. Plan a burn that raises perigee while keeping apogee in place.",
        (Objective.Circularize, _) => "Start at the low point. Your fuel margin leaves little room to correct a poorly timed burn.",
        (Objective.Descend, Difficulty.Easy) => "Return to a lower mapping orbit. Burn retrograde to lower perigee, coast to the cyan ring, then burn retrograde again.",
        (Objective.Descend, Difficulty.Normal) => "Plan a transfer to the inner ring. Save enough fuel to circularize when you reach the new low point.",
        (Objective.Descend, _) => "Leave a circular observation orbit for a lower mapping pass. Split a tight fuel budget between departure and arrival.",
        (Objective.Trim, Difficulty.Easy) => "Start at perigee. Slow down here to bring the high point down to the outer ring. Leave the low point on the inner ring.",
        (Objective.Trim, Difficulty.Normal) => "Approaching the low point. Shorten the orbit without changing the altitude of your closest pass.",
        (Objective.Trim, _) => "Start at the high point. Only one end of this orbit needs to change. Avoid spending fuel on the other.",
        (Objective.Reshape, Difficulty.Easy) => "Raise the low point first, then lower the high point. Plan the second burn on the orbit created by the first.",
        (Objective.Reshape, Difficulty.Normal) => "Narrow the altitude range with two burns. Save enough fuel for the opposite side of the orbit.",
        (Objective.Reshape, _) => "Start at perigee. Both ends need work. Choose the order of your burns and keep each altitude within 5 km.",
        (Objective.Widen, Difficulty.Easy) => "Stretch the orbit in both directions. Raise the high point to the outer ring, then lower the low point to the inner ring.",
        (Objective.Widen, Difficulty.Normal) => "Start at apogee. You can lower perigee first. Watch the predicted low point carefully before committing.",
        (Objective.Widen, _) => "Start in a circle halfway between the rings. Create an ellipse, then widen it from the opposite side.",
        (Objective.Climb, Difficulty.Easy) => "Combine the climb from Mission 01 with the circularization from Mission 02. Coast between the two prograde burns.",
        (Objective.Climb, Difficulty.Normal) => "Plan departure and arrival together. Reaching the ring is only the first step. Save fuel to stay there.",
        (Objective.Climb, _) => "Start at apogee with little fuel to spare. Choose your departure point carefully and plan both burns before ignition.",
        (Objective.Period, Difficulty.Easy) => "Your satellite completes a lap too soon. Burn prograde and follow the period readout. Any safe orbit with the right timing counts.",
        (Objective.Period, Difficulty.Normal) => "Change the length of a lap without worrying about a specific altitude. Use the maneuver preview to check the period.",
        (Objective.Period, _) => "Start at apogee with just enough fuel for an efficient burn. Hit the schedule within three seconds per revolution.",
        (Objective.Tilt, Difficulty.Easy) => "Start in the equatorial plane. Use Normal thrust to tilt your orbit. Any direction of tilt counts.",
        (Objective.Tilt, Difficulty.Normal) => "Approaching apogee. Compare the inclination change from equal Normal burns at different points on the orbit.",
        (Objective.Tilt, _) => "Start at perigee. Your budget cannot buy a full plane change at this speed. Choose your burn location carefully.",
        (Objective.Recovery, Difficulty.Easy) => "Your next low point is only 200 km up. Burn Prograde near the first apogee to lift it. You lose the spacecraft if it flies below 250 km.",
        (Objective.Recovery, _) => $"Your current path drops to {definition.Perigee} km. You have one pass at the high point before the spacecraft falls below the 250 km safety limit.",
        (Objective.LongExposure, Difficulty.Easy) => "A camera needs extra time near the high point of each lap. Aim for about 552 × 1,437 km. Check both the period and the eccentricity.",
        (Objective.LongExposure, _) => "The camera must dwell near apogee without slipping off its schedule. Change the shape and size of the orbit together.",
        (Objective.InclinedArrival, _) => $"Relay is gaining on you at 700 km. Its orbit tilts {definition.RelayTilt}° north through your starting point. Line up the planes, descend and match speeds.",
        (Objective.TimedOrbit, Difficulty.Easy) => "A short lap alone is no longer enough. Lower perigee to about 519 km, then lower apogee to make the orbit nearly circular.",
        (Objective.TimedOrbit, Difficulty.Normal) => "Hit a 95-minute schedule without large altitude swings. Plan departure and arrival burns using both preview readings.",
        (Objective.TimedOrbit, _) => "Your entire starting orbit is too high. Work backward from the required period to find your arrival altitude.",
        (Objective.Realign, Difficulty.Easy) => "Start tilted 1.5°. Remove the tilt at apogee, raise perigee there, then lower apogee from the new low point.",
        (Objective.Realign, Difficulty.Normal) => "Leave a 2.5° survey plane for an equatorial relay orbit. Both altitude limits need adjustment. Choose the order carefully.",
        (Objective.Realign, _) => "Start tilted 3° at perigee. Reducing apogee too early makes the plane change expensive. Budget for three maneuvers.",
        (Objective.Switchback, Difficulty.Easy) => "Lift apogee, tilt the orbit at that slow point, then lower perigee. Normal thrust in either direction can create the tilt.",
        (Objective.Switchback, Difficulty.Normal) => "Widen the orbit and rotate its plane. Decide which altitude to change before spending fuel on inclination.",
        (Objective.Switchback, _) => "A 4° plane change at your current speed costs too much. Use the transfer itself to create a cheaper opportunity.",
        (Objective.Pursuit, _) => $"Relay is ahead at {definition.Target:N0} km. Your lower orbit gains on it. Pick a departure time that puts both ships at transfer apogee together.",
        (Objective.DropIn, _) => "Relay is behind at 700 km and gaining fast. Descend to meet it. Budget for braking at both ends of the transfer.",
        (Objective.Crossing, _) => $"Your orbit is tilted {definition.InitialTilt}°. Meet Relay in its equatorial orbit at {definition.Target:N0} km. A crossing alone leaves too much sideways speed.",
        (Objective.Phase, Difficulty.Easy) => "Relay is 3° ahead on the same orbit. Use a shorter lap to catch up, then restore your speed. Fly manually or use maneuver nodes.",
        (Objective.Phase, Difficulty.Normal) => "Relay trails by 6°. Let it gain on you for a lap, then match velocity. The automatic planner is off for this exercise.",
        (Objective.Phase, _) => "Relay is 18° ahead. A single catch-up lap would take you too low and cost too much. Plan a multi-orbit drift.",
        (Objective.Transfer, Difficulty.Easy) => "Start below both rings. Raise the high point to the outer ring, coast there, then lift the low point to the inner ring.",
        (Objective.Transfer, Difficulty.Normal) => "Move the entire orbit above your current apogee. Plan the arrival burn on the transfer ellipse.",
        (Objective.Transfer, _) => "Leave a low observation orbit for a higher relay orbit. Save propellant for arrival and stop short of circularizing.",
        (Objective.Shape, Difficulty.Easy) => "Turn a circle into an ellipse. Eccentricity measures how stretched it is. Watch it increase as you burn prograde.",
        (Objective.Shape, Difficulty.Normal) => "Many orbits share the same eccentricity. Choose a safe way to increase the difference between your high and low points.",
        (Objective.Shape, _) => "You start near the minimum safe perigee. Find a way to stretch the orbit without violating that limit.",
        (_, Difficulty.Easy) => "Pause, then open Maneuvers → Plan burn. Leave Prograde selected. Adjust Duration until the preview touches the dashed ring. Schedule the burn and resume.",
        (_, Difficulty.Normal) => "Start on approach to perigee. Plan your burn with a limited fuel supply. The cyan ring marks the target altitude.",
        _ => "Start at apogee with a tight fuel budget. The first opportunity to fire may not be the best one. Timing matters."
    };

    public static string Hint(this MissionDefinition mission, int step, bool overshot)
    {
        var task = mission.Task;
        var level = mission.Level;
        if (task == Objective.Recovery)
            return step switch
            {
                0 => "You’re still climbing. Open Maneuvers now and check the time to apogee in Detailed data.",
                1 => "Choose Prograde, then select Apogee in the draft. The burn starts half its duration before the high point. Watch perigee rise as you lengthen it.",
                _ => "Watch both predicted altitudes. Adjust duration to bring perigee to 500 km. Shift the start time if apogee moves too far."
            };
        if (task == Objective.LongExposure)
            return step switch
            {
                0 => "Period fixes the semi-major axis. Eccentricity tells you how far the two ends sit from that average radius.",
                1 => "For a 105-minute lap the semi-major axis is about 7,373 km. Multiply by 1 ± 0.06 and subtract Earth’s radius for the target altitudes.",
                _ => "Aim for apogee near 1,437 km from perigee. At the new high point, lift perigee to 552 km. Fine-tune until both readings match."
            };
        if (task == Objective.InclinedArrival)
            return step switch
            {
                0 => "Cross into Relay’s plane while you’re still high and slow. The two planes meet at your starting point and again half an orbit later.",
                1 => $"Center an Anti-Normal burn half a lap from the start. Aim for {mission.RelayTilt}° inclination. Check the two orbit lines are parallel.",
                _ => "Center a Retrograde burn 25 s after that plane change. Lower perigee to 700 km. Coast there and brake again to stay alongside Relay."
            };
        if (task == Objective.TimedOrbit)
            return (level, step) switch
            {
                (Difficulty.Hard, 0) => "Period fixes the semi-major axis. With eccentricity near zero, how far should both ends be from Earth’s center?",
                (Difficulty.Normal, 0) => "A single retrograde burn can hit the period while leaving too much eccentricity. Where should the second burn go?",
                (_, 0) => "Plan Retrograde at apogee until perigee is about 519 km. Stop and coast to that low point.",
                (_, 1) => "A circular 95-minute orbit is about 519 km high. Reach that low point first. Your transfer period should still be longer than 95 minutes.",
                _ => "At the new perigee, burn retrograde to bring apogee down. Tune until the period is 5,700 s and eccentricity is near zero."
            };
        if (task == Objective.Realign)
            return (level, step) switch
            {
                (Difficulty.Hard, 0) => "Both apsides lie on the equator. What happens to the cost of leveling the orbit if you lower the high point first?",
                (Difficulty.Normal, 0) => "The high point is a descending equator crossing. Which direction cancels the downward velocity?",
                (_, 0) => "Center a Normal burn on apogee to reduce inclination. Watch for the minimum, then stop.",
                (_, 1) => "At the high crossing, remove the tilt with Normal thrust and raise perigee with Prograde. You can revisit the crossing next lap.",
                _ => "Once perigee is 600 km and tilt is near zero, burn Retrograde at perigee to lower apogee to 800 km. Check all three readings."
            };
        if (task == Objective.Switchback)
            return (level, step) switch
            {
                (Difficulty.Hard, 0) => "A given sideways impulse turns a slower velocity vector further. How can you slow down by accelerating first?",
                (Difficulty.Normal, 0) => "One of the altitude changes creates a better place to tilt the plane. Which one?",
                (_, 0) => "At perigee burn Prograde until apogee reaches 1,600 km. Coast there before changing the plane.",
                (_, 1) => "Plan Normal at the new 1,600 km apogee. Aim for 4°. Reserve some fuel to adjust perigee.",
                _ => "Near that same high point, use Retrograde to lower perigee to 400 km. Wait another lap if needed. Recheck inclination."
            };
        if (task == Objective.Crossing)
            return step switch
            {
                0 when level == Difficulty.Hard => "Where can you remove the tilt without leaving the target plane? Check which way you cross the equator.",
                0 => "Plan Normal thrust at the descending equator crossing, half a lap from launch. Bring inclination close to zero.",
                1 => $"Center the plane change near 2,963 s. Then burn Prograde to raise apogee to {mission.Target:N0} km. Relay must reach that point with you.",
                _ => "Center departure near 2,988 s. Circularize with Prograde half a transfer period later. Residual tilt of 0.03° alone costs nearly 4 m/s."
            };
        if (task is Objective.Pursuit or Objective.DropIn)
        {
            bool up = task == Objective.Pursuit;
            string direction = up ? "Prograde" : "Retrograde";
            int departure = up ? level switch { Difficulty.Easy => 180, Difficulty.Normal => 450, _ => 900 }
                : level switch { Difficulty.Easy => 240, Difficulty.Normal => 600, _ => 1200 };
            return step switch
            {
                0 when level == Difficulty.Hard => "During half your transfer period, will Relay travel more or less than 180°? The difference sets the gap at departure.",
                0 => up ? "Let the lead shrink. Use Prograde to lift apogee to Relay’s altitude. You need some lead left when you depart."
                    : "Let Relay gain on you. Use Retrograde to lower perigee to 700 km while Relay is still behind.",
                1 => $"Center the first burn near {departure:N0} s on the mission clock. Aim for {mission.Target:N0} km at the opposite end. Note the predicted period.",
                _ => $"Center a second {direction} burn half a transfer period after departure. Circularize at {mission.Target:N0} km. If you miss along track, adjust departure time."
            };
        }
        if (task == Objective.Phase)
            return (level, step) switch
            {
                (Difficulty.Hard, 0) => "An 18° gap equals 5% of one lap. How could you spread that change over more than one revolution?",
                (Difficulty.Normal, 0) => "Relay is behind. Should your temporary orbit take more or less time to go around?",
                (_, 0) => "Burn Retrograde to shorten one lap. Coast back to the burn location, then use Prograde to match Relay’s speed.",
                (_, 1) => "Relay takes about 5,926 s per lap. Change your period by that time × gap in degrees / 360 / number of laps. Shorter catches up, longer falls back.",
                (Difficulty.Easy, _) => "Aim for a 5,876.2 s lap. Near the next apogee, reverse your first burn. Leave a little space ahead of Relay.",
                (Difficulty.Normal, _) => "Plan Prograde for a 6,025.8 s lap. At the next perigee use Retrograde to restore your original speed. Leave a small separation.",
                _ => "Aim for a 5,778.1 s lap. Queue Prograde at the second apogee. Set Wait to two laps minus half the combined burn time."
            };
        if (task == Objective.Shape)
            return (level, step) switch
            {
                (Difficulty.Hard, 0) => "Eccentricity equals the difference of the two orbital radii divided by their sum. Which radius can you safely change?",
                (Difficulty.Normal, 0) => "Increasing apogee or decreasing perigee can stretch the orbit. Check how low perigee would go.",
                (_, 0) => "Select Prograde. Use short bursts until the eccentricity readout approaches 0.05.",
                (_, 1) => "Plan a prograde burn at perigee to increase apogee while keeping your low point safe.",
                _ => "Tune the node using the mission preview. If eccentricity passes 0.0500, shorten the burn."
            };
        if (task == Objective.Period)
            return (level, step) switch
            {
                (Difficulty.Hard, 0) => "Which point gives the most orbital energy per unit of prograde thrust? Your fuel margin is small.",
                (Difficulty.Normal, 0) => "A longer period needs a larger semi-major axis. Does the final orbit have to be circular?",
                (_, 0) => "Select Prograde and burn in short bursts. Watch the period rise toward 6,000 seconds.",
                (_, 1) => "Plan a prograde burn at perigee. The average of the two orbital radii determines the period, so leave the orbit elliptical.",
                _ => "Tune duration until the preview period is 1 h 40 min. If you overshoot, shorten the burn or correct retrograde near perigee."
            };
        if (task == Objective.Tilt)
            return (level, step) switch
            {
                (Difficulty.Hard, 0) => "Where does the same sideways impulse turn your velocity vector through the largest angle?",
                (Difficulty.Normal, 0) => "A plane change costs less at low speed. Where are you moving slowest?",
                (_, 0) => "Select Normal and thrust at 1x. Watch inclination rise toward 3 degrees. Stop thrust to finish.",
                (_, 1) => "Place a Normal maneuver near apogee. Either Normal or Anti-Normal can tilt an equatorial orbit.",
                _ => "Adjust the burn until the inclination preview reaches 3 degrees. Check the live angle after the burn and make small corrections at the same point."
            };
        if (task == Objective.Widen)
            return (level, step) switch
            {
                (Difficulty.Hard, 0) => "A circle has no unique low point. How will your first burn determine where the second one belongs?",
                (Difficulty.Normal, 0) => "You start at the high point. Which direction of thrust will bring the opposite side closer to Earth?",
                (_, 0) => "At perigee, burn prograde until apogee reaches 1,000 km. Coast to that new high point.",
                (_, 1) => "Burn retrograde at apogee to lower perigee to 300 km. Burn prograde at perigee to raise apogee to 1,000 km.",
                _ => "Check both predicted altitudes. If perigee falls below 300 km, shorten the retrograde burn or correct prograde at apogee."
            };
        if (task == Objective.Climb)
            return (level, step) switch
            {
                (Difficulty.Hard, 0) => "Which burn can you postpone until you are at the final altitude? Avoid raising the same end twice.",
                (Difficulty.Normal, 0) => "Plan the climb in two stages. How much fuel will you need after reaching the target ring?",
                (_, 0) => "Burn prograde until apogee reaches 1,000 km. Stop thrust and coast to the high point.",
                (_, 1) => "Place a prograde burn at perigee to raise apogee to 1,000 km. Put a second prograde burn at the new apogee.",
                _ => "Tune the second burn until perigee reaches 1,000 km. Stop when the altitudes meet or the orbit will stretch again."
            };
        if (task == Objective.Trim)
            return (level, step) switch
            {
                (Difficulty.Hard, 0) => "Which end of your orbit is already correct? What happens to that altitude if you change speed there?",
                (Difficulty.Normal, 0) => "Remove energy without lowering the low point. Think about which end a burn affects most.",
                (_, 0) => "At perigee, select Retrograde. Use short bursts at 1x and watch apogee fall toward 700 km.",
                (_, 1) => "Plan a retrograde maneuver at perigee. Stop while the orbit is still elliptical.",
                _ => "Tune duration until apogee reads 700 km. If you went too low, use a short prograde correction at perigee."
            };
        if (task == Objective.Reshape)
            return (level, step) switch
            {
                (Difficulty.Hard, 0) => "One end needs more altitude and the other needs less. Which change can you make from your current position?",
                (Difficulty.Normal, 0) => "Plan two burns in opposite directions. Each should change the altitude across the orbit.",
                (_, 0) => "At apogee, burn prograde until perigee reaches 600 km. Coast to the new low point.",
                (_, 1) => "Prograde at apogee raises perigee. Retrograde at perigee lowers apogee. Either order works.",
                _ => "Target 600 km at the low point and 800 km at the high point. Place your second node on the updated orbit, half a turn after the first."
            };
        if (task == Objective.Circularize)
            return (level, step) switch
            {
                (Difficulty.Hard, 0) => "Which point already lies on the target circle? Change your speed there to keep that altitude.",
                (Difficulty.Normal, 0) => "The low point needs to rise. Where can you burn to move the opposite side?",
                (_, 0) => "At apogee, select Prograde and thrust in short bursts. Watch perigee climb toward 1,000 km.",
                (_, 1) => "Plan a prograde burn at apogee. Stop when the two altitudes meet. More thrust will raise apogee instead.",
                _ => "Check both predicted altitudes. If apogee is too high, use a short retrograde correction at perigee."
            };
        if (task == Objective.Descend)
            return (level, step) switch
            {
                (Difficulty.Hard, 0) => "Touching the target circle is only half the journey. Where will you need to change speed again?",
                (Difficulty.Normal, 0) => "Lower the low point first. Which direction takes energy out of the orbit?",
                (_, 0) => "Select Retrograde at apogee. Burn until perigee reaches 400 km, then stop thrust and coast.",
                (_, 1) => "Burn retrograde at apogee to lower perigee to 400 km. Wait until the spacecraft reaches that low point.",
                _ => "Burn retrograde again at the new perigee until apogee reaches 400 km. If perigee dips too low, correct prograde at apogee."
            };
        if (overshot)
            return "Your apogee is too high. A short retrograde burn near perigee brings the far side down. Check that perigee stays above 250 km.";
        return (level, step) switch
        {
            (Difficulty.Hard, 0) => "At which point in this orbit are you moving fastest? Think about where the same change in speed adds the most orbital energy.",
            (Difficulty.Normal, 0) => "A short prograde burn changes the opposite side of the orbit most. Which side needs to move?",
            (Difficulty.Easy, 0) => "A Prograde burn speeds you up along your orbit. Open Maneuvers and select Plan burn. Try a few seconds of Duration and watch the far side rise.",
            (_, 1) => "Burning at apogee raises perigee first. To raise apogee efficiently, aim for the lowest point of the orbit. In a circular orbit you can start anywhere.",
            _ => "Plan a Prograde burn near perigee. Adjust Duration until the preview shows apogee near 1,000 km. Select Schedule burn and let the clock run."
        };
    }
}
