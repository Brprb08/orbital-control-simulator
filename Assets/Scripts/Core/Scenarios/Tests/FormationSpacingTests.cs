using System;
using NUnit.Framework;
using Unity.Mathematics;
using Sample = FormationSpacing.Sample;
using Status = FormationSpacing.Status;

public class FormationSpacingTests
{
    private const double Mu = 398.600408824;
    private readonly FormationSpacing monitor = new();

    private static ConstellationDefinition Layout(int slots = 10, double eccentricity = 0) =>
        new("Fleet", 900, 7000000, eccentricity, 52, 0, 0, 360, 5, slots, 1, 0, 100);

    private static Sample At(int slot, double offset = 0, int slots = 10)
    {
        double angle = math.radians(360.0 * slot / slots + offset);
        double3 radial = new(1, 0, 0);
        double3 tangent = new(0, Math.Sin(math.radians(52.0)), Math.Cos(math.radians(52.0)));
        return new Sample {
            Slot = slot,
            Position = 700 * (radial * Math.Cos(angle) + tangent * Math.Sin(angle)),
            Velocity = Math.Sqrt(Mu / 700) * (tangent * Math.Cos(angle) - radial * Math.Sin(angle))
        };
    }

    [Test]
    public void OneDisplacedMemberChangesTwoGapsButOnlyOneReading()
    {
        var layout = Layout();
        var fleet = ConstellationGenerator.Generate(layout, Mu * 1e12, 10000);
        var moved = ConstellationGenerator.Generate(
            new ConstellationDefinition("Fleet", 900, 7000000, 0, 52, 0, 0, 360, 5, 10, 1, 1, 100),
            Mu * 1e12, 10000);
        int flagged = 0;
        for (int plane = 0; plane < 5; plane++)
        {
            var samples = new Sample[10];
            for (int i = 0; i < samples.Length; i++)
            {
                int index = 10 * plane + i;
                var spawn = (index == 23 ? moved : fleet)[index].Spawn;
                samples[i] = new Sample { Slot = i, Position = spawn.Position.ToDouble3(), Velocity = spawn.Velocity.ToDouble3() };
            }
            monitor.Measure(samples, samples.Length, layout, Mu, 0);
            var result = monitor.Measure(samples, samples.Length, layout, Mu, FormationSpacing.HoldSeconds);
            Assert.AreEqual(plane == 2 ? 1 : 0, result.Drifting);
            Assert.IsFalse(result.NeedsReview);
            Assert.AreEqual(plane == 2 ? 1 : 0, result.SpreadDegrees, .00002);
            for (int i = 0; i < samples.Length; i++)
            {
                var reading = samples[i].Reading;
                bool displaced = plane == 2 && i == 3;
                Assert.AreEqual(displaced ? Status.Drifting : Status.Nominal, reading.State);
                Assert.AreEqual(displaced ? 1 : 0, reading.ErrorDegrees, .00002);
                if (reading.State == Status.Drifting) flagged++;
            }
        }
        Assert.AreEqual(1, flagged);
    }

    [TestCase(.01, 15.0, 1)]
    [TestCase(.4, -73.0, -2)]
    [TestCase(.72, 180.0, 4)]
    [TestCase(.96, 359.0, 2)]
    public void EllipticalDeploymentPreservesFirstAngleAndSpacesByTime(double e, double start, int phase)
    {
        double a = 700 / (1 - e);
        var design = new ConstellationDefinition("Test", 900, a * 10000, e, 52, 35, 20, 360, 3, 5, phase, start);
        var fleet = ConstellationGenerator.Generate(design, Mu * 1e12, 10000);
        var anchor = KeplerUtils.FromElements(a * 10000, e, 52, 20, 35, start, Mu * 1e12);
        Assert.Less(math.distance(fleet[0].Spawn.ExactPosition, FrameUtils.EciToSimulation(anchor.r, 10000)), 1e-8);
        Assert.Less(math.distance(fleet[0].Spawn.ExactVelocity, FrameUtils.EciToSimulation(anchor.v, 10000)), 1e-10);

        // Recover time from periapsis directly from radius and radial motion,
        // without using the generator's anomaly conversions or the monitor.
        double Mean(double3 r, double3 v)
        {
            double sinE = math.dot(r, v) / (e * Math.Sqrt(Mu * a));
            double cosE = (1 - math.length(r) / a) / e;
            return Math.Atan2(sinE, cosE) - e * sinE;
        }
        double origin = Mean(fleet[0].Spawn.ExactPosition, fleet[0].Spawn.ExactVelocity);
        var samples = new Sample[design.SatellitesPerPlane];
        for (int plane = 0; plane < design.Planes; plane++)
        {
            for (int slot = 0; slot < samples.Length; slot++)
            {
                var spawn = fleet[plane * samples.Length + slot].Spawn;
                samples[slot] = new Sample { Slot = slot, Plane = plane,
                    Position = spawn.ExactPosition, Velocity = spawn.ExactVelocity };
                double actual = math.degrees(Mean(spawn.ExactPosition, spawn.ExactVelocity) - origin);
                double expected = 360.0 * (slot / 5.0 + phase * plane / 15.0);
                Assert.AreEqual(0, FormationSpacing.Wrap(actual - expected), 1e-8);
            }
            var result = monitor.Measure(samples, samples.Length, design, Mu, 0);
            Assert.AreEqual(samples.Length, result.Eligible);
            Assert.Less(result.SpreadDegrees, 1e-8);
            foreach (var member in samples) Assert.AreEqual(Status.Nominal, member.Reading.State);
        }
    }

    [TestCase(.009)]
    [TestCase(.011)]
    [TestCase(.05)]
    public void RaisedOrbitKeepsTimeSlotsWhileTheVisibleGapsChange(double e)
    {
        const double a = 820;
        double period = 2 * Math.PI * Math.Sqrt(a * a * a / Mu);
        var p = new double3(a * (1 - e), 0, 0);
        var v = new double3(0, 0, Math.Sqrt(Mu * (1 + e) / (a * (1 - e))));
        var samples = new Sample[3];
        var layout = Layout(3);
        double maxGapError = 0;
        for (int step = 0; step < 36; step++)
        {
            double now = period * step / 36;
            for (int i = 0; i < samples.Length; i++)
            {
                samples[i].Slot = i;
                Assert.True(KeplerPropagator.TryPropagateUniversal(p, v, Mu, now + period * i / 3,
                    out samples[i].Position, out samples[i].Velocity));
            }
            double gap = math.degrees(Math.Acos(math.dot(math.normalize(samples[0].Position),
                math.normalize(samples[1].Position))));
            maxGapError = Math.Max(maxGapError, Math.Abs(gap - 120));
            var report = monitor.Measure(samples, samples.Length, layout, Mu, now);
            Assert.AreEqual(3, report.Eligible);
            Assert.Less(report.SpreadDegrees, 1e-6);
            foreach (var sample in samples) Assert.AreEqual(Status.Nominal, sample.Reading.State);
        }
        Assert.Greater(maxGapError, 1);
    }

    [Test]
    public void EscapeAndRadialStatesCannotVoteOnRaisedOrbits()
    {
        var samples = new[] { At(0), At(1), At(2), At(3) };
        samples[2].Velocity *= 1.5;
        samples[3].Velocity = samples[3].Position * .0005;
        var report = monitor.Measure(samples, samples.Length, Layout(), Mu, 0);
        Assert.AreEqual(2, report.Eligible);
        Assert.AreEqual(Status.Unavailable, samples[2].Reading.State);
        Assert.AreEqual(Status.Unavailable, samples[3].Reading.State);
    }

    [Test]
    public void CommonRotationAndVacanciesPreserveTheAssignedSlots()
    {
        var samples = new[] { At(9, 179.7), At(1, 179.7), At(6, 179.7), At(3, 179.7), At(0, 178.7) };
        monitor.Measure(samples, samples.Length, Layout(), Mu, 0);
        Array.Reverse(samples);
        monitor.Measure(samples, samples.Length, Layout(), Mu, FormationSpacing.HoldSeconds);
        Assert.AreEqual(Status.Drifting, samples[0].Reading.State);
        Assert.AreEqual(-1, samples[0].Reading.ErrorDegrees, 1e-8);
        for (int i = 1; i < samples.Length; i++) Assert.AreEqual(Status.Nominal, samples[i].Reading.State);
    }

    [Test]
    public void EquatorialDeploymentPreservesTheAscendingNodeRotation()
    {
        const double a = 7000000;
        foreach (double e in new[] { 0.0, .05 })
        foreach (double inclination in new[] { 0.0, 179.99999, 180.0 })
        {
            var (r,v) = KeplerUtils.FromElements(a, e, inclination, 90, 0, 0, Mu * 1e12);
            Assert.AreEqual(0, r.x, 1e-7);
            Assert.AreEqual(a * (1 - e), r.y, 1e-7);
            double speed = Math.Sqrt(Mu * 1e12 * (1 + e) / (a * (1 - e)));
            Assert.AreEqual(inclination == 0 ? -speed : speed, v.x, 1e-7);
        }
    }

    [Test]
    public void EquatorialOrbitsUseTheDirectionOfFlight([Values(1, -1)] int direction)
    {
        var samples = new Sample[10];
        for (int i = 0; i < samples.Length; i++)
        {
            double angle = direction * math.radians(36.0 * i + (i == 0 ? 1 : 0));
            samples[i] = new Sample {
                Slot = i,
                Position = 700 * new double3(Math.Cos(angle), 0, Math.Sin(angle)),
                Velocity = direction * Math.Sqrt(Mu / 700) * new double3(-Math.Sin(angle), 0, Math.Cos(angle))
            };
        }
        monitor.Measure(samples, samples.Length, Layout(), Mu, 0);
        Assert.AreEqual(1, samples[0].Reading.ErrorDegrees, 1e-8);
    }

    [Test]
    public void SplitPlaneIsAmbiguousAndInvalidMembersCannotVote()
    {
        var samples = new[] { At(0), At(1, 2), At(2), At(3, 2), At(4), At(5) };
        samples[4].Busy = true;
        samples[5].Velocity = default;
        var plane = monitor.Measure(samples, samples.Length, Layout(), Mu, 0);
        Assert.IsTrue(plane.NeedsReview);
        Assert.AreEqual(0, plane.Drifting);
        Assert.AreEqual(2, plane.SpreadDegrees, 1e-8);
        for (int i = 0; i < 4; i++) Assert.AreEqual(Status.Ambiguous, samples[i].Reading.State);
        Assert.AreEqual(Status.Busy, samples[4].Reading.State);
        Assert.AreEqual(Status.Unavailable, samples[5].Reading.State);
        monitor.Measure(samples, 2, Layout(), Mu, 1000);
        Assert.AreEqual(Status.Ambiguous, samples[0].Reading.State);
        monitor.Measure(samples, 1, Layout(), Mu, 2000);
        Assert.AreEqual(Status.Unavailable, samples[0].Reading.State);
        var ellipse = monitor.Measure(samples, 4, Layout(eccentricity: .2), Mu, 3000);
        Assert.AreEqual(4, ellipse.Eligible);
        Assert.True(ellipse.NeedsReview);
    }

    [Test]
    public void SustainedErrorRequiresTheSameDirectionAndHysteresisPreventsFlicker()
    {
        var samples = new[] { At(0), At(1), At(2) };
        Status Update(double seconds, double offset)
        {
            var previous = samples[2].Reading;
            samples[2] = At(2, offset);
            samples[2].Reading = previous;
            monitor.Measure(samples, samples.Length, Layout(), Mu, seconds);
            return samples[2].Reading.State;
        }
        double hold = FormationSpacing.HoldSeconds;
        Assert.AreEqual(Status.Observing, Update(0, 1));
        Assert.AreEqual(Status.Observing, Update(hold - 1, 1));
        Assert.AreEqual(Status.Observing, Update(hold, -1));
        Assert.AreEqual(Status.Drifting, Update(2 * hold, -1));
        Assert.AreEqual(Status.Drifting, Update(3 * hold, -FormationSpacing.EnterDegrees * .8));
        Assert.AreEqual(Status.Nominal, Update(4 * hold, 0));
        Assert.AreEqual(Status.Observing, Update(5 * hold, 1));
    }
}
