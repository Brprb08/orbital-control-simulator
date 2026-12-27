// Illustrative engine settings. Only thrust and specific impulse identify a
// preset. Throttle, masses and the fuel limit belong to the spacecraft.
internal static class EnginePresets
{
    internal const string Custom = "Custom";

    internal static readonly (string Name, float Thrust, float Isp)[] Choices =
    {
        ("Ion (0.237 N)", .237f, 4190f),
        ("Low thrust (1 N)", 1f, 3000f),
        ("Monopropellant (22 N)", 22f, 220f),
        ("Bipropellant (450 N)", 450f, 320f),
        ("Standard (10 kN)", 10000f, 300f),
        ("High thrust (50 kN)", 50000f, 300f),
        ("Upper stage (100 kN)", 100000f, 450f)
    };

    // Both selectors reserve item zero for manual settings. Derive the name
    // from the saved values so loading a scenario never depends on list order.
    internal static int SelectedIndex(float thrust, float isp)
    {
        for (int i = 0; i < Choices.Length; i++)
            if (Choices[i].Thrust == thrust && Choices[i].Isp == isp) return i + 1;
        return 0;
    }
}
