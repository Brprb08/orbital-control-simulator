using System;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using Difficulty = MissionDefinition.Difficulty;
using Objective = MissionDefinition.Objective;

public sealed class CoverageSurveyTests
{
    private const double Mu = PhysicsConstants.GDouble * 5.972168e24;
    private const float Radius = 637.81f;

    private static CoverageSurvey Survey(MissionRules rules)
    {
        var network = new GroundStations(null, false);
        rules.InitializeNetwork(network);
        return new CoverageSurvey(rules, network, Radius);
    }

    [Test]
    public void DesignLocksTheNetworkAndProtectsOriginalFlightNumbers()
    {
        var mission = new MissionDefinition(Difficulty.Normal, Objective.FillTheGaps);
        Assert.AreEqual(19, mission.Number);
        Assert.AreEqual(90, mission.Target);
        Assert.False(mission.AltitudeGoal);
        Assert.False(mission.MeetsGoal(90, 90));
        Assert.AreEqual(12, mission.Rules.SatelliteLimit);
        Assert.False(mission.Rules.AllowNetworkEdit || mission.Rules.AllowOrbitEdit || mission.Rules.AllowPlacement);
        Assert.AreEqual(3, Survey(mission.Rules).Stations.Length);
        Assert.Throws<ArgumentOutOfRangeException>(() => FillTheGaps.Rules(4, 4, 900, 70, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => FillTheGaps.Rules(6, 2, 1201, 70, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => FillTheGaps.Rules(6, 2, 449, 70, 1));
        var overlap = FillTheGaps.Rules(4, 3, 700, 65, 1);
        Assert.Throws<ArgumentException>(() => FillTheGaps.PreviewPaths(overlap, Mu * 1e12));
    }

    [TestCase(false, 10)]
    [TestCase(true, 9)]
    public void HardLimitsApplyToTheDesignerAndToTheSelectedFleet(bool outage, int capacity)
    {
        var task = outage ? Objective.DeadAir : Objective.FillTheGaps;
        var hard = new MissionDefinition(Difficulty.Hard, task);
        Assert.AreEqual(capacity, hard.Rules.SatelliteLimit);
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            FillTheGaps.Rules(6, 2, 1000, 70, 1, outage, Difficulty.Hard));
        var normal = FillTheGaps.Rules(6, 2, 1000, 70, 1, outage);
        Assert.Throws<ArgumentException>(() => new MissionDefinition(Difficulty.Hard, task, normal));
    }

    [Test]
    public void TenSpacecraftCanMeetTheHardTargetInEveryHour()
    {
        var mission = new MissionDefinition(Difficulty.Hard, Objective.FillTheGaps);
        var design = FillTheGaps.Rules(5, 2, 1100, 80, 2, level: Difficulty.Hard);
        var score = FillTheGaps.Forecast(Survey(design), FillTheGaps.PreviewPaths(design, Mu * 1e12), Mu, default);
        Assert.AreEqual(10, score.Reached);
        Assert.IsTrue(score.Passes(mission.Target));
        Assert.IsFalse(score.Passes(100));
    }

    [Test]
    public void LaunchPreviewDrawsTheFleetOnTopOfEarth()
    {
        var root = new GameObject("Designer", typeof(RectTransform), typeof(Canvas));
        try
        {
            var earth = new GameObject("Earth");
            earth.transform.SetParent(root.transform);
            var area = (RectTransform)root.transform;
            area.sizeDelta = new Vector2(800, 400);
            var preview = ConstellationPreview.Create(area, earth.AddComponent<NBody>());
            var layout = FillTheGaps.Start.Constellation.Value;
            var members = ConstellationGenerator.Generate(layout, Mu * 1e12, SimulationUnits.MetersPerUnit, FillTheGaps.Limit);
            preview.Show(new PlacementSpawnBuilder.ConstellationSpawnData(layout, members), Quaternion.identity);
            Canvas.ForceUpdateCanvases();
            Assert.AreEqual(9, preview.Count);
            Assert.Greater(preview.transform.GetSiblingIndex(), root.GetComponentInChildren<PreviewEarth>().transform.GetSiblingIndex());
            Assert.Greater(preview.canvasRenderer.GetMesh().vertexCount, 500);
        }
        finally { UnityEngine.Object.DestroyImmediate(root); }
    }

    [Test]
    public void OppositePlanesSkipCoincidentLaunchSlots()
    {
        CollectionAssert.AreEqual(new[] { 0, 2 }, FillTheGaps.SafePhases(4, 3, 700, 65));
        CollectionAssert.AreEqual(new[] { 1, 3, 5 }, FillTheGaps.SafePhases(6, 2, 1000, 70));
        Assert.IsEmpty(FillTheGaps.SafePhases(4, 2, 700, 90));
    }

    [TestCase(0)]
    [TestCase(55)]
    [TestCase(90)]
    public void DesignerOnlyOffersPhasesWithSeparatedLaunches(int inclination)
    {
        for (int planes = 1; planes <= FillTheGaps.Limit; planes++)
        for (int slots = 1; slots * planes <= FillTheGaps.Limit; slots++)
        {
            var phases = FillTheGaps.SafePhases(planes, slots, 450, inclination);
            for (int phase = 0; phase < planes; phase++)
            {
                var rules = FillTheGaps.Rules(planes, slots, 450, inclination, phase);
                var members = ConstellationGenerator.Generate(rules.Constellation.Value, Mu * 1e12,
                    SimulationUnits.MetersPerUnit, FillTheGaps.Limit);
                bool overlap = false;
                for (int i = 0; i < members.Count; i++)
                for (int j = 0; j < i; j++)
                    overlap |= math.distance(members[i].Spawn.ExactPosition, members[j].Spawn.ExactPosition)
                        * SimulationUnits.MetersPerUnit <= 2 * SatelliteSizing.DefaultPhysicalRadiusMeters;
                Assert.AreEqual(!overlap, phases.Contains(phase), $"{planes} × {slots}, phase {phase}");
            }
        }
    }

    [TestCase(6, 2, 1000, 70, 1, true, true)]
    [TestCase(5, 2, 1000, 80, 2, true, true)]
    [TestCase(5, 2, 900, 80, 2, false, true)]
    [TestCase(4, 3, 900, 65, 0, true, false)]
    public void WorstHourAndReachabilityAreIndependent(int planes, int perPlane, int altitude,
        int inclination, int phase, bool enough, bool reachable)
    {
        var rules = FillTheGaps.Rules(planes, perPlane, altitude, inclination, phase);
        var result = FillTheGaps.Forecast(Survey(rules), FillTheGaps.PreviewPaths(rules, Mu * 1e12), Mu, default);
        Assert.AreEqual(24, result.FinishedHours);
        Assert.AreEqual(enough, result.Percent(result.WorstHour) >= 90);
        Assert.AreEqual(reachable, result.Reached == result.Total);
        Assert.AreEqual(enough && reachable, result.Passes(90));
        for (int i = 0; i < 24; i++) Assert.LessOrEqual(result.Percent(result.WorstHour), result.Percent(i));
        if (!enough) Assert.Greater(result.Percent(result.WorstHour), 89);
        if (!reachable) Assert.AreEqual(-1, result.ContactTime(result.FirstMiss));
    }

    private static CoverageSurvey PolarStation()
    {
        var network = new GroundStations(null);
        network.SetMask(120, 15);
        network.TryPlace(Vector3.up);
        return new CoverageSurvey(FillTheGaps.Rules(1, 1, 700, 70, 0), network, Radius);
    }

    [Test]
    public void AShortPassBetweenFrameEndpointsIsCountedOnce()
    {
        var survey = PolarStation();
        survey.Positions[0] = new double3(-300, 700, 0);
        survey.Velocities[0] = new double3(300, 0, 0);
        survey.Advance(0);
        Assert.Zero(survey.Reached);
        survey.Positions[0] = new double3(300, 700, 0);
        survey.Advance(2);
        Assert.AreEqual(1, survey.Reached);
        Assert.AreEqual(1, survey.ContactTime(0));
    }

    [TestCase(5400, true)]
    [TestCase(5401, false)]
    public void ContactDeadlineIncludesTheLastSecond(int first, bool reached)
    {
        var survey = PolarStation();
        survey.Positions[0] = new double3(0, -700, 0);
        survey.Advance(0);
        survey.Advance(first - 1);
        survey.Positions[0] = new double3(0, 700, 0);
        survey.Advance(first);
        Assert.AreEqual(reached, survey.Reached == 1);
        Assert.AreEqual(reached ? first : -1, survey.ContactTime(0));
    }

    [Test]
    public void HourBoundaryStartsANewGridAndOverlappingFootprintsCountOnce()
    {
        var one = Survey(FillTheGaps.Rules(1, 1, 700, 70, 0));
        var two = Survey(FillTheGaps.Rules(1, 2, 700, 70, 0));
        foreach (var survey in new[] { one, two })
        {
            Array.Fill(survey.Positions, new double3(0, -700, 0));
            survey.Advance(0);
            survey.Advance(3599);
            double angle = math.radians(SimulationSky.Greenwich(FillTheGaps.Start.StartUtc.AddHours(1)) - 35);
            Array.Fill(survey.Positions, new double3(500 * math.cos(angle), 500, 500 * math.sin(angle)));
            survey.Advance(3600);
            Assert.AreEqual(1, survey.FinishedHours);
            Assert.Zero(survey.Percent(0));
            Assert.Greater(survey.Percent(1), 0);
            Assert.False(survey.Passes(0));
        }
        Assert.AreEqual(one.Percent(1), two.Percent(1));
    }

    [Test]
    public void SameCoastGivesTheSameScoreAcrossWarpSteps()
    {
        var rules = FillTheGaps.Rules(3, 3, 700, 55, 1);
        CoverageSurvey Fly(int step)
        {
            var paths = FillTheGaps.PreviewPaths(rules, Mu * 1e12);
            var score = Survey(rules);
            for (int t = 0; t <= 7200; t += step)
            {
                for (int i = 0; i < paths.Length; i++)
                    Assert.True(paths[i].At(Mu, t, out score.Positions[i], out score.Velocities[i]));
                score.Advance(t);
            }
            return score;
        }
        var slow = Fly(5);
        var fast = Fly(50);
        for (int h = 0; h < 2; h++)
            for (int cell = 0; cell < CoverageSurvey.Cells; cell++)
                Assert.AreEqual(slow.Seen(h, cell), fast.Seen(h, cell));
        for (int i = 0; i < slow.Total; i++) Assert.AreEqual(slow.ContactTime(i), fast.ContactTime(i));
    }
}
