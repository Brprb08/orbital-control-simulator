public enum RequirementType
{
    RotateViewRMB, ZoomScroll, SwitchSatelliteTrack, SwitchToEarthCam, ChangedTimeScale,
    SwitchToFreeCam, MoveFree, RotateViewRMBFree, EnterPosition, EnterMass, EnterRadius,
    PlaceSatellite, AddVelocity, SetVelocity, Engine, ApplyThrust, ClickSetupForNode,
    PlaceManeuverNode, Rendezvous, Target, SurveyStarted, SurveyDelivered,
    FitOrbit, VisitPerigee, VisitApogee, DetailedData, ReviewTransfer, GroundStation
}

public readonly struct TutorialStep
{
    public readonly string Topic, Title, Body, Tip;
    public readonly (RequirementType Action, string Label)[] Practice;

    public TutorialStep(string topic, string title, string body,
        params (RequirementType Action, string Label)[] practice)
    {
        Topic = topic;
        Title = title;
        Body = body;
        Practice = practice;
        Tip = null;
    }

    public TutorialStep(string topic, string title, string body, string tip)
        : this(topic, title, body)
    {
        Tip = tip;
    }
}
