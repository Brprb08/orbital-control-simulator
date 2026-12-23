using System;
using System.Globalization;
using sgp4;

// TLE and GP share one unrounded set of SGP4 mean elements. TEME is mapped
// onto the sandbox equatorial axes at insertion. Live physics then takes over.
internal sealed class GpElements
{
    internal string Name, Catalog;
    internal string DisplayName => string.IsNullOrWhiteSpace(Name) ? "NORAD " + Catalog : Name;
    internal DateTime Epoch;
    internal double Motion, Ecc, Inc, Node, Arg, Anomaly, BStar;

    internal void Validate()
    {
        static bool Angle(double d) => d >= 0 && d < 360;
        if (!(Motion > 0 && Motion < 20 && Ecc >= 0 && Ecc < 1 && Inc >= 0 && Inc <= 180 &&
            Angle(Node) && Angle(Arg) && Angle(Anomaly) && double.IsFinite(BStar)))
            throw new FormatException("Invalid mean motion, eccentricity, angle or BSTAR.");
        if (!string.IsNullOrWhiteSpace(Name) && !SimulationLimits.ValidText(Name, 128))
            throw new FormatException("Invalid satellite name.");
    }

    internal bool Propagate(DateTime utc, out Vector3d position, out Vector3d velocity,
        out double axisMeters, out double eccentricity)
    {
        position = velocity = default;
        axisMeters = eccentricity = 0;
        const double rad = Math.PI / 180;
        var rec = new ElsetRec
        {
            whichconst = SGP4.wgs72, satid = Catalog,
            jdsatepoch = 2451544.5 + (Epoch.Date - new DateTime(2000, 1, 1)).TotalDays,
            jdsatepochF = Epoch.TimeOfDay.TotalDays,
            bstar = BStar, inclo = Inc * rad, nodeo = Node * rad, argpo = Arg * rad,
            mo = Anomaly * rad, ecco = Ecc, no_kozai = Motion * (2 * Math.PI / 1440)
        };
        var r = new double[3];
        var v = new double[3];
        if (!SGP4.sgp4init('i', rec) || rec.error != 0 ||
            !SGP4.sgp4(rec, (utc - Epoch).TotalMinutes, r, v) || rec.error != 0) return false;
        for (int i = 0; i < 3; i++)
            if (!double.IsFinite(r[i]) || !double.IsFinite(v[i])) return false;
        position = 1000 * new Vector3d(r[0], r[1], r[2]);
        velocity = 1000 * new Vector3d(v[0], v[1], v[2]);
        axisMeters = rec.am * rec.radiusearthkm * 1000;
        eccentricity = rec.em;
        return true;
    }
}

public static class TLEParser
{
    public static bool TryPropagate(
        string line1, string line2, DateTime whenUtc,
        out Vector3d rEci_m, out Vector3d vEci_mps, out DateTime tleEpochUtc)
        => TryPropagate(line1, line2, whenUtc, out rEci_m, out vEci_mps, out tleEpochUtc, out _, out _);

    public static bool TryPropagate(
        string line1, string line2, DateTime whenUtc,
        out Vector3d rEci_m, out Vector3d vEci_mps, out DateTime tleEpochUtc,
        out double semiMajorAxisMeters, out double eccentricity)
    {
        semiMajorAxisMeters = eccentricity = 0;
        rEci_m = vEci_mps = default;
        tleEpochUtc = default;
        try
        {
            var elements = Parse(line1, line2);
            if (!elements.Propagate(whenUtc, out rEci_m, out vEci_mps, out semiMajorAxisMeters, out eccentricity))
                return false;
            tleEpochUtc = elements.Epoch;
            return true;
        }
        catch (FormatException) { return false; }
        catch (OverflowException) { return false; }
    }

    internal static GpElements Parse(string line1, string line2)
    {
        string a = line1?.TrimEnd(), b = line2?.TrimEnd();
        if (!ValidLine(a, '1') || !ValidLine(b, '2') || a.Substring(2, 5) != b.Substring(2, 5))
            throw new FormatException("Check both 69-character TLE lines, catalog numbers and checksums.");
        var inv = CultureInfo.InvariantCulture;
        double Field(int start, int length) => double.Parse(b.Substring(start, length), NumberStyles.Float, inv);
        int year = int.Parse(a.Substring(18, 2), NumberStyles.None, inv);
        double day = double.Parse(a.Substring(20, 12), NumberStyles.AllowDecimalPoint, inv);
        string drag = a.Substring(53, 8);
        double bstar = 0;
        if (!string.IsNullOrWhiteSpace(drag))
        {
            if ((drag[0] != '-' && drag[0] != '+' && drag[0] != ' ') || (drag[6] != '+' && drag[6] != '-'))
                throw new FormatException("Invalid TLE BSTAR.");
            bstar = (drag[0] == '-' ? -1 : 1) * int.Parse(drag.Substring(1, 5), NumberStyles.None, inv)
                * Math.Pow(10, int.Parse(drag.Substring(6), NumberStyles.AllowLeadingSign, inv) - 5);
        }
        string id = a.Substring(2, 5).Trim();
        if (char.IsLetter(id[0]))
            id = (10 + "ABCDEFGHJKLMNPQRSTUVWXYZ".IndexOf(id[0])).ToString(inv) + id.Substring(1);
        var elements = new GpElements
        {
            Catalog = int.Parse(id, inv).ToString(inv), Epoch = TleEpochToUtc(year, day),
            Motion = Field(52, 11), Ecc = ParseEcc(b.Substring(26, 7)),
            Inc = Field(8, 8), Node = Field(17, 8), Arg = Field(34, 8), Anomaly = Field(43, 8),
            BStar = bstar
        };
        elements.Validate();
        return elements;
    }

    private static DateTime TleEpochToUtc(int yy, double dayOfYear)
    {
        int year = (yy >= 57) ? (1900 + yy) : (2000 + yy);
        DateTime jan1 = new DateTime(year, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        if (!double.IsFinite(dayOfYear) || dayOfYear < 1 || dayOfYear >= (DateTime.IsLeapYear(year) ? 367 : 366))
            throw new FormatException("Invalid TLE epoch day.");
        int whole = (int)Math.Floor(dayOfYear) - 1; // day 1 → Jan 1
        double frac = dayOfYear - Math.Floor(dayOfYear);
        return jan1.AddDays(whole).AddTicks((long)Math.Round(frac * TimeSpan.TicksPerDay));
    }

    /// <summary>
    /// Parses a TLE eccentricity field like "0001234" into 0.0001234.
    /// </summary>
    private static double ParseEcc(string s)
    {
        if (s.Length != 7) throw new FormatException("Invalid TLE eccentricity.");
        for (int i = 0; i < s.Length; i++)
            if (s[i] < '0' || s[i] > '9') throw new FormatException("Invalid TLE eccentricity.");
        return int.Parse(s, CultureInfo.InvariantCulture) * 1e-7;
    }

    private static bool ValidLine(string line, char number)
    {
        if (line == null || line.Length != 69 || line[0] != number || line[1] != ' ' ||
            line[68] < '0' || line[68] > '9') return false;
        string catalog = line.Substring(2, 5).TrimStart();
        if (catalog.Length == 0) return false;
        for (int i = 0; i < catalog.Length; i++)
        {
            char c = catalog[i];
            bool alpha5 = i == 0 && catalog.Length == 5 && c >= 'A' && c <= 'Z' && c != 'I' && c != 'O';
            if (!alpha5 && (c < '0' || c > '9')) return false;
        }
        int checksum = 0;
        for (int i = 0; i < 68; i++)
        {
            char c = line[i];
            if (c >= '0' && c <= '9') checksum += c - '0';
            else if (c == '-') checksum++;
        }
        return checksum % 10 == line[68] - '0';
    }
}
