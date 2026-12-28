using System;
using UnityEngine;
using System.Globalization;

/// <summary>
/// A helper for parsing string inputs into Unity types.
/// Mainly used to convert comma-separated numbers into Vector3s or validate mass values.
/// </summary>
public static class ParsingUtils
{
    /// <summary>
    /// Attempts to parse a string like "1.0, 2.0, 3.0" into a Vector3/>.
    /// </summary>
    /// <param name="input">The comma-separated string to parse.</param>
    /// <param name="result">Output parameter receiving the parsed Vector3.</param>
    /// <returns>
    /// True if parsing succeeded and three float values were found; otherwise false.
    /// </returns>
    public static bool TryParseVector3(string input, out Vector3 result)
    {
        result = Vector3.zero;
        if (string.IsNullOrWhiteSpace(input)) return false;
        int first = input.IndexOf(',');
        if (first < 0) return false;
        int second = input.IndexOf(',', first + 1);
        if (second < 0 || input.IndexOf(',', second + 1) >= 0) return false;

        static bool Number(ReadOnlySpan<char> token, out float value) =>
            float.TryParse(token.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value) && float.IsFinite(value);
        if (Number(input.AsSpan(0, first), out float x) &&
            Number(input.AsSpan(first + 1, second - first - 1), out float y) &&
            Number(input.AsSpan(second + 1), out float z))
        {
            result = new Vector3(x, y, z);
            return true;
        }

        return false;
    }


    /// <summary>
    /// Validates and parses a mass value from a string.
    /// Only allows numeric values between 500 and 1,000,000 kg.
    /// </summary>
    /// <param name="input">The string representing mass.</param>
    /// <param name="mass">Output parameter receiving the parsed mass if valid.</param>
    /// <returns>
    /// True if input is a number within the valid range; false otherwise.
    /// </returns>
    public static bool TryParseMass(string input, out float mass)
    {
        mass = 0f;

        if (string.IsNullOrWhiteSpace(input))
            return false;

        if (!float.TryParse(input, NumberStyles.Float, CultureInfo.InvariantCulture, out float parsedMass) || !float.IsFinite(parsedMass))
            return false;

        if (parsedMass < SimulationLimits.MinSatelliteMassKg || parsedMass > SimulationLimits.MaxSatelliteMassKg)
            return false;

        mass = parsedMass;
        return true;
    }
}
