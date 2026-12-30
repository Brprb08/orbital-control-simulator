using System;
using Unity.Mathematics;

// The observation grid uses equal steps in longitude and sine latitude.
// Cell centres have the same weight, including near a pole or the date line.
internal readonly struct SurveyRegion
{
    internal const int Columns = 16, Rows = 8, Cells = Columns * Rows;
    internal const double Width = 75, Height = 35, LatitudeLimit = 90 - Height / 2;
    internal static readonly SurveyRegion Atlantic = new(42.5, -37.5);

    internal readonly double Latitude, Longitude;
    internal double West => Longitude - Width / 2;
    internal double South => Latitude - Height / 2;
    internal double North => Latitude + Height / 2;
    private readonly double low, high;

    internal SurveyRegion(double latitude, double longitude)
    {
        Latitude = Math.Clamp(latitude, -LatitudeLimit, LatitudeLimit);
        Longitude = Wrap(longitude);
        low = Math.Sin(math.radians(Latitude - Height / 2));
        high = Math.Sin(math.radians(Latitude + Height / 2));
    }

    internal static double Wrap(double lon) => lon - 360 * Math.Floor((lon + 180) / 360);
    internal double RowLatitude(double row) => math.degrees(Math.Asin(math.lerp(low, high, row / Rows)));
    internal double ColumnLongitude(double column) => Wrap(West + Width * column / Columns);

    internal int CellAt(double latitude, double longitude)
    {
        double delta = Wrap(longitude - Longitude) + Width / 2;
        if (delta < 0 || delta >= Width || latitude < South || latitude > North) return -1;
        int r = (int)(Rows * (Math.Sin(math.radians(latitude)) - low) / (high - low));
        return Columns * Math.Clamp(r, 0, Rows - 1) + (int)(Columns * delta / Width);
    }

    internal static int RowsAboveHorizon(double3 p, double3[] normals, double3[] surfaces, CoverageMask mask)
    {
        if (mask.Elevation < 0) return (1 << Rows) - 1;
        // For every latitude, the same longitude maximizes dot(p, normal).
        // All points on a parallel share dot(surface, normal) on WGS84.
        // If even that column is below the horizon, skip the entire row.
        int best = 0;
        double high = double.NegativeInfinity;
        for (int col = 0; col < Columns; col++)
        {
            ref readonly var n = ref normals[col];
            double score = p.x * n.x + p.z * n.z;
            if (score > high) { high = score; best = col; }
        }
        int visible = 0;
        const double roundoff = 1e-8;
        for (int row = 0; row < Rows; row++)
        {
            int nearest = row * Columns + best;
            if (math.dot(p - surfaces[nearest], normals[nearest]) >= -roundoff)
                visible |= 1 << row;
        }
        return visible;
    }

    internal void Sites(double radius, double3[] normals, double3[] surfaces)
    {
        for (int i = 0; i < Cells; i++)
        {
            double lon = math.radians(ColumnLongitude(i % Columns + .5));
            double y = math.lerp(low, high, (i / Columns + .5) / Rows);
            double horizontal = Math.Sqrt(1 - y * y);
            normals[i] = new double3(-Math.Cos(lon) * horizontal, y, -Math.Sin(lon) * horizontal);
            surfaces[i] = Wgs84.Surface(normals[i], radius);
        }
    }
}
