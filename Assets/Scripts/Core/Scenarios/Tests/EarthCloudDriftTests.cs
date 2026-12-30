using NUnit.Framework;
using UnityEngine;

public sealed class EarthCloudDriftTests
{
    private const double Day = 86400;

    [Test]
    public void TextureStartsAlignedAndWindsMoveInOppositeDirections()
    {
        Assert.AreEqual(Vector4.zero, EarthCloudDrift.OffsetsAt(0));
        Vector4 uv = EarthCloudDrift.OffsetsAt(Day);
        // Texture coordinates move opposite to the feature seen on the surface.
        Assert.That(-uv.x * 360, Is.EqualTo(-3).Within(1e-5));
        Assert.That(-uv.y * 360, Is.EqualTo(5).Within(1e-5));
    }

    [TestCase(72)]
    [TestCase(120)]
    [TestCase(360)]
    public void FullTurnStaysContinuousAtTheLongitudeSeam(int days)
    {
        double t = days * Day;
        var before = EarthCloudDrift.OffsetsAt(t - 60);
        var after = EarthCloudDrift.OffsetsAt(t + 60);
        Assert.That(Mathf.DeltaAngle(before.x * 360, after.x * 360), Is.EqualTo(3 * 120 / Day).Within(.00005));
        Assert.That(Mathf.DeltaAngle(before.y * 360, after.y * 360), Is.EqualTo(-5 * 120 / Day).Within(.00005));
    }

    [Test]
    public void LongWarpPreservesSubMinuteMotionAndAnExactReturnToTheSameTime()
    {
        const double epoch = 360000 * Day + 15;
        var first = EarthCloudDrift.OffsetsAt(epoch);
        var second = EarthCloudDrift.OffsetsAt(epoch + 1);
        Assert.Greater(second.x, first.x);
        Assert.Less(second.y, first.y);
        Assert.AreEqual(first, EarthCloudDrift.OffsetsAt(epoch));
        Assert.That(first.x, Is.EqualTo(EarthCloudDrift.OffsetsAt(15).x).Within(1e-9));
        Assert.That(first.y, Is.EqualTo(EarthCloudDrift.OffsetsAt(15).y).Within(1e-9));
    }
}
