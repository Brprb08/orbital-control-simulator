using System;
using NUnit.Framework;

public class GpImportTests
{
    [TestCase("[78?.2]8.]}")]
    [TestCase("[4*e3\n3 ]82")]
    [TestCase("[1]1]")]
    [TestCase("[]{}")]
    public void MalformedPasteReturnsAUserFacingFormatError(string text)
    {
        Assert.Throws<FormatException>(() => GpImporter.Parse(text));
    }

    [Test]
    public void JsonRejectsMalformedLaterRecordsAndNonScalarFields()
    {
        Assert.Throws<FormatException>(() => GpImporter.Parse("[" + Json + ",{}]"));
        Assert.Throws<FormatException>(() => GpImporter.Parse(Json + Json));
        Assert.Throws<FormatException>(() => GpImporter.Parse(Json.Replace("\"ISS (ZARYA)\"", "[]")));
        Assert.Throws<FormatException>(() => GpImporter.Parse(Json.Replace("\"ISS (ZARYA)\"", "{}")));
        Assert.AreEqual("25544", GpImporter.Parse("  [" + Json + "]  ")[0].Catalog);
    }

    [Test]
    public void LargeMalformedPastesAreRejectedAndCustomHeadersStillWork()
    {
        string commas = new string(',', 250000);
        Assert.False(ParsingUtils.TryParseVector3(commas, out _));
        Assert.Throws<FormatException>(() => GpImporter.Parse(commas));
        Assert.Throws<FormatException>(() => GpImporter.Parse(string.Concat(
            System.Linq.Enumerable.Repeat("1\n", SimulationLimits.MaxSatellites * 3 + 1))));
        var record = GpImporter.Parse(Header + ",EXTRA\r\n" + Iss + ",\"quoted, field\"")[0];
        Assert.AreEqual("25544", record.Catalog);
        Assert.True(ParsingUtils.TryParseVector3(" 1.5e2 , -2 , 0 ", out var v));
        Assert.AreEqual(150, v.x);
        Assert.AreEqual(-2, v.y);
        Assert.AreEqual(0, v.z);
    }

    [Test]
    public void NamesPreserveValidPairsAndRejectBrokenUnicode()
    {
        Assert.True(SimulationLimits.ValidText("Flight \U0001F6F0", 128));
        Assert.False(SimulationLimits.ValidText("Flight \uD800", 128));
        Assert.False(SimulationLimits.ValidText("\uDC00A", 128));
        Assert.False(SimulationLimits.ValidText("A\uD800B", 128));
    }

    [Test]
    public void CircularPolarOrbitKeepsCenterBasedElementsWhileSurfaceHeightChanges()
    {
        const double radius = 700;
        const double mass = 5.972e24;
        double speed = Math.Sqrt(PhysicsConstants.GDouble * mass / radius);
        var equator = new Unity.Mathematics.double3(radius,0,0);
        var pole = new Unity.Mathematics.double3(0,radius,0);
        var expected = OrbitalCalculations.RadialAltitudeKm(radius,PhysicsConstants.EarthRadiusUnits);
        foreach (var p in new[] { equator,pole })
        {
            var v = new Unity.Mathematics.double3(-p.y,p.x,0)*(speed/radius);
            var elements = OrbitalCalculations.CalculateOrbitalParameters(mass,default,p,v);
            Assert.IsTrue(elements.isValid);
            Assert.AreEqual(radius,elements.semiMajorAxis,.0001);
            foreach (float apsis in new[] { elements.apogeeRadius,elements.perigeeRadius })
                Assert.AreEqual(expected,OrbitalCalculations.RadialAltitudeKm(apsis,PhysicsConstants.EarthRadiusUnits),.001);
        }
        Assert.AreEqual(621.863,expected,1e-6);
        Assert.AreEqual(21.3847,(Wgs84.Height(pole)-Wgs84.Height(equator))*SimulationUnits.KilometersPerUnit,.0001);
    }

    [Test]
    public void IssHeightUsesEllipsoidAtSameEpoch()
    {
        var iss = GpImporter.Parse(Header + "\n" + Iss)[0];
        Assert.IsTrue(iss.Propagate(iss.Epoch.AddMinutes(12), out var r, out _, out _, out _));
        var p = FrameUtils.EciToSimulation(r, SimulationUnits.MetersPerUnit);
        Assert.AreEqual(414.019, (Unity.Mathematics.math.length(p) - PhysicsConstants.EarthRadiusUnits)
            * SimulationUnits.KilometersPerUnit, .002);
        Assert.AreEqual(420.958, Wgs84.Height(p) * SimulationUnits.KilometersPerUnit, .002);
    }

    [TestCase(0)]
    [TestCase(-45)]
    [TestCase(90)]
    public void GeodeticHeightAndContactAgree(double degrees)
    {
        double lat = degrees * Math.PI / 180;
        var up = new Unity.Mathematics.double3(Math.Cos(lat), Math.Sin(lat), 0);
        var site = Wgs84.Surface(up);
        Assert.IsTrue(Wgs84.Inside(site - up * .0001));
        Assert.IsFalse(Wgs84.Inside(site + up * .0001));
        Assert.AreEqual(42, Wgs84.Height(site + up * 42), 1e-8);
        if (degrees == 90) Assert.AreEqual(635.675231425, site.y, 1e-8);
    }

    private const string Header = "OBJECT_NAME,OBJECT_ID,EPOCH,MEAN_MOTION,ECCENTRICITY,INCLINATION,RA_OF_ASC_NODE,ARG_OF_PERICENTER,MEAN_ANOMALY,EPHEMERIS_TYPE,CLASSIFICATION_TYPE,NORAD_CAT_ID,ELEMENT_SET_NO,REV_AT_EPOCH,BSTAR,MEAN_MOTION_DOT,MEAN_MOTION_DDOT";
    private const string Iss = "ISS (ZARYA),1998-067A,2026-12-23T12:15:03.526272,15.49964450,.0006747,51.6328,83.0428,159.0065,201.1202,0,U,25544,999,60110,.81399E-4,.4187E-4,0";
    private const string Json = "{\"OBJECT_NAME\":\"ISS (ZARYA)\",\"NORAD_CAT_ID\":25544,\"EPOCH\":\"2026-12-23T12:15:03.526272Z\",\"MEAN_MOTION\":15.49964450,\"ECCENTRICITY\":0.0006747,\"INCLINATION\":51.6328,\"RA_OF_ASC_NODE\":83.0428,\"ARG_OF_PERICENTER\":159.0065,\"MEAN_ANOMALY\":201.1202,\"BSTAR\":8.1399e-5}";
    private const string Vanguard = "1 00005U 58002B   00179.78495062  .00000023  00000-0  28098-4 0  4753\n2 00005  34.2682 348.7242 1859667 331.7664  19.3264 10.82419157413667";
    private const string Deep = "1 04632U 70093B   04031.91070959 -.00000084  00000-0  10000-3 0  9955\n2 04632  11.4628 273.1101 1450506 207.6000 143.9350  1.20231981 44145";

    // Vallado et al. verification files SGP4-VER.TLE and tcppver.out.
    [TestCase(Vanguard, 360, -7154.03120202, -3783.17682504, -3536.19412294, 4.741887409, -4.151817765, -2.093935425)]
    [TestCase(Deep, -5184, -29020.02587128, 13819.84419063, -5713.33679183, -1.768068390, -3.235371192, -.395206135)]
    [TestCase("1 08195U 75081A   06176.33215444  .00000099  00000-0  11873-3 0   813\n2 08195  64.1586 279.0717 6877146 264.7651  20.2257  2.00491383225656",
        120, 15223.91713658, -17852.95881713, 25280.39558224, 1.079041732, .875187372, 2.485682813)]
    [TestCase("1 14128U 83058A   06176.02844893 -.00000158  00000-0  10000-3 0  9627\n2 14128  11.4384  35.2134 0011562  26.4582 333.5652  0.98870114 46093",
        120, 18263.33439094, 38159.96004751, 4186.18304085, -2.744396611, 1.255583260, .528558932)]
    public void ReferenceState(string text, int minutes, double x, double y, double z, double vx, double vy, double vz)
    {
        var item = GpImporter.Parse(text)[0];
        Assert.IsTrue(item.Propagate(item.Epoch.AddMinutes(minutes), out var r, out var v, out _, out _));
        Assert.AreEqual(x * 1000, r.x, .02);
        Assert.AreEqual(y * 1000, r.y, .02);
        Assert.AreEqual(z * 1000, r.z, .02);
        Assert.AreEqual(vx * 1000, v.x, .00002);
        Assert.AreEqual(vy * 1000, v.y, .00002);
        Assert.AreEqual(vz * 1000, v.z, .00002);
    }

    [Test]
    public void IssFormatsAgree()
    {
        var epoch = new DateTime(2026,12,23,12,15,3,DateTimeKind.Utc).AddTicks(5262720);
        foreach (var text in new[] { Header + "\r\n" + Iss, Iss, Json, "[" + Json + "]" })
        {
            var row = GpImporter.Parse(text)[0];
            Assert.AreEqual("ISS (ZARYA)", row.Name);
            Assert.AreEqual(epoch, row.Epoch);
            Assert.AreEqual(.000081399, row.BStar, 1e-12);
            Assert.IsTrue(row.Propagate(epoch, out var r, out _, out _, out _));
            Assert.That(r.magnitude, Is.InRange(6700000, 6900000));
        }
    }

    [Test]
    public void Batches()
    {
        var rows = GpImporter.Parse("0 VANGUARD 1\n" + Vanguard + "\r\n" + Deep);
        Assert.AreEqual(2, rows.Count);
        Assert.AreEqual("VANGUARD 1", rows[0].Name);
        Assert.AreEqual(2, GpImporter.Parse("[" + Json + "," + Json.Replace("25544","123456789") + "]").Count);
        rows = GpImporter.Parse(Iss + "\n" + Iss.Replace("25544", "100001").Replace("ISS (ZARYA)", "\"Test, One\""));
        Assert.AreEqual("Test, One", rows[1].Name);
        Assert.AreEqual("100001", rows[1].Catalog);
        Assert.Throws<FormatException>(() => GpImporter.Parse(Iss + "\n" + Iss));
        Assert.Throws<FormatException>(() => GpImporter.Parse(Vanguard + "\n1 1234"));
        Assert.Throws<FormatException>(() => GpImporter.Parse(Iss.Replace("51.6328","NaN")));
        Assert.Throws<FormatException>(() => GpImporter.Parse(Json.Replace("25544","-1")));
        Assert.Throws<FormatException>(() => GpImporter.Parse("[{"));
    }
}
