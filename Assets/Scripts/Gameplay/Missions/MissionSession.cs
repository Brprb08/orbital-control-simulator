using System;
using UnityEngine;

// Owned by the flight console. A retry keeps the original sandbox suspended.
internal sealed class MissionSession
{
    private readonly MissionConsole sandbox;
    private readonly SceneHandoff scenes;
    private MissionDefinition mission;
    private MissionConsole flight;

    private MissionSession(MissionConsole source, MissionDefinition definition)
    {
        sandbox = source;
        mission = definition;
        scenes = new SceneHandoff(source.gameObject.scene, Begin, Failed);
    }

    internal static MissionSession Start(MissionConsole source, MissionDefinition definition)
    {
        var session = new MissionSession(source, definition);
        session.scenes.Load(definition.Rules);
        return session;
    }

    private void Begin(SimContext ctx)
    {
        flight = ctx.UIRoot.References.Missions;
        if (!flight) throw new InvalidOperationException("The mission console did not initialize.");
        flight.RestoreDesignsFrom(sandbox);
        flight.Begin(mission, this);
    }

    private void Failed(Exception error)
    {
        Debug.LogException(error);
        flight = null;
        sandbox.ReturnFromFlight(mission, returnToSandbox: false);
        sandbox.Notify("Could not start mission. " + error.GetBaseException().Message);
    }

    internal void Leave(MissionDefinition next, bool returnToSandbox = false)
    {
        if (!flight) return;
        sandbox.RestoreDesignsFrom(flight);
        flight = null;
        if (next != null) mission = next;
        scenes.LeaveMission(next?.Rules, () => sandbox.ReturnFromFlight(mission, returnToSandbox));
    }
}
