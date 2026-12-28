using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Xml;
using System.Xml.Linq;

internal static class GpImporter
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static readonly string[] Columns = ("OBJECT_NAME,OBJECT_ID,EPOCH,MEAN_MOTION,ECCENTRICITY," +
        "INCLINATION,RA_OF_ASC_NODE,ARG_OF_PERICENTER,MEAN_ANOMALY,EPHEMERIS_TYPE,CLASSIFICATION_TYPE," +
        "NORAD_CAT_ID,ELEMENT_SET_NO,REV_AT_EPOCH,BSTAR,MEAN_MOTION_DOT,MEAN_MOTION_DDOT").Split(',');

    internal static List<GpElements> Parse(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) throw new FormatException("Paste TLE lines, GP CSV or GP JSON.");
        if (text.Length > 4 * 1024 * 1024) throw new FormatException("Paste up to 4 MB at a time.");
        text = text.Trim().TrimStart('\uFEFF').TrimStart();
        var result = new List<GpElements>();
        var seen = new HashSet<string>();
        void Add(GpElements element)
        {
            if (result.Count >= SimulationLimits.MaxSatellites)
                throw new FormatException("Too many satellites in one import.");
            if (!seen.Add(element.Catalog)) throw new FormatException($"Duplicate NORAD ID {element.Catalog}.");
            result.Add(element);
        }

        try
        {
            if (text.StartsWith("{") || text.StartsWith("["))
            {
                ReadJson(text, Add);
            }
            else
            {
                var lines = ReadLines(text);
                if (lines.Length == 0) throw new FormatException("Empty import.");
                static bool FirstLine(string s) => s.StartsWith("1 ", StringComparison.Ordinal) && !s.Contains(",");
                if (FirstLine(lines[0]) || (lines.Length > 1 && FirstLine(lines[1])))
                {
                    for (int i = 0; i < lines.Length;)
                    {
                        string name = null;
                        if (!FirstLine(lines[i]) || (i + 1 < lines.Length && FirstLine(lines[i + 1])))
                        {
                            name = lines[i++].Trim();
                            if (name.StartsWith("0 ")) name = name.Substring(2).Trim();
                        }
                        if (i + 1 >= lines.Length) throw new FormatException("Incomplete TLE pair.");
                        var entry = TLEParser.Parse(lines[i], lines[i + 1]);
                        entry.Name = name;
                        entry.Validate();
                        Add(entry);
                        i += 2;
                    }
                }
                else
                {
                    var columns = Columns;
                    for (int i = 0; i < lines.Length; i++)
                    {
                        // A custom header can define additional columns. Data rows must match it.
                        bool possibleHeader = i == 0 && lines[i].IndexOf("EPOCH", StringComparison.OrdinalIgnoreCase) >= 0;
                        var values = CsvRow(lines[i], possibleHeader ? int.MaxValue : columns.Length);
                        if (i == 0 && values.Any(s => s.Equals("EPOCH", StringComparison.OrdinalIgnoreCase)))
                        {
                            columns = values;
                            continue;
                        }
                        if (values.Length != columns.Length) throw new FormatException("CSV column count mismatch. Include the header for nonstandard column order.");
                        var row = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        for (int j = 0; j < columns.Length; j++)
                            if (!row.TryAdd(columns[j], values[j])) throw new FormatException("Duplicate CSV column.");
                        Add(FromFields(row));
                    }
                }
            }
        }
        catch (Exception ex) when (ex is FormatException || ex is OverflowException ||
            ex is XmlException || ex is System.Runtime.Serialization.SerializationException)
        {
            throw new FormatException($"Record {result.Count + 1}: {(ex is XmlException ? "Invalid GP JSON." : ex.Message)}", ex);
        }
        if (result.Count == 0) throw new FormatException("No satellite records found.");
        return result;
    }

    private static string[] ReadLines(string text)
    {
        using var reader = new System.IO.StringReader(text);
        var lines = new List<string>();
        while (reader.ReadLine() is string line)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            // The longest supported record is a named two-line element set.
            if (lines.Count >= 3 * SimulationLimits.MaxSatellites)
                throw new FormatException("Too many satellites in one import.");
            lines.Add(line);
        }
        return lines.ToArray();
    }

    private static string[] CsvRow(string line, int columns)
    {
        var fields = new List<string>();
        var value = new StringBuilder();
        bool quoted = false, closed = false;
        foreach (char c in line)
        {
            if (c == '"')
            {
                if (quoted) { quoted = false; closed = true; }
                else if (closed) { value.Append('"'); quoted = true; closed = false; }
                else if (value.Length == 0) quoted = true;
                else throw new FormatException("Unexpected quote in CSV.");
            }
            else if (c == ',' && !quoted)
            {
                if (fields.Count + 1 >= columns)
                    throw new FormatException("CSV column count mismatch. Include the header for nonstandard column order.");
                fields.Add(value.ToString().Trim());
                value.Clear();
                closed = false;
            }
            else if (!closed) value.Append(c);
            else if (!char.IsWhiteSpace(c)) throw new FormatException("Unexpected text after CSV quote.");
        }
        if (quoted) throw new FormatException("Unclosed CSV quote.");
        fields.Add(value.ToString().Trim());
        return fields.ToArray();
    }

    private static void ReadJson(string text, Action<GpElements> add)
    {
        // Read one record at a time so the satellite limit also bounds large pasted arrays.
        using var reader = JsonReaderWriterFactory.CreateJsonReader(Encoding.UTF8.GetBytes(text),
            new XmlDictionaryReaderQuotas { MaxDepth = 8, MaxStringContentLength = 16384 });
        try
        {
            reader.MoveToContent();
            if (reader.GetAttribute("type") == "array")
            {
                reader.ReadStartElement();
                while (reader.MoveToContent() == XmlNodeType.Element) ReadRecord();
                reader.ReadEndElement();
            }
            else ReadRecord();
            if (reader.MoveToContent() != XmlNodeType.None) throw new FormatException("Unexpected data after GP JSON.");
        }
        catch (Exception ex) when (ex is InvalidOperationException or IndexOutOfRangeException)
        {
            // Mono's XmlJsonReader can throw either exception while closing malformed arrays.
            throw new FormatException("Invalid GP JSON.", ex);
        }

        void ReadRecord()
        {
            if (reader.GetAttribute("type") != "object") throw new FormatException("Expected GP JSON objects.");
            var item = (XElement)XNode.ReadFrom(reader);
            var row = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var field in item.Elements())
                if ((string)field.Attribute("type") is "array" or "object" ||
                    !row.TryAdd(field.Name.LocalName, field.Value.Trim()))
                    throw new FormatException("Expected unique, flat GP JSON fields.");
            add(FromFields(row));
        }
    }

    private static GpElements FromFields(Dictionary<string, string> row)
    {
        string Read(string key) => row.TryGetValue(key, out string value) ? value : "";
        double Number(string key)
        {
            if (double.TryParse(Read(key), NumberStyles.Float, Inv, out double value) && double.IsFinite(value)) return value;
            throw new FormatException($"Missing or invalid {key}.");
        }
        void Check(string key, string expected)
        {
            string value = Read(key);
            if (value.Length != 0 && !value.Equals(expected, StringComparison.OrdinalIgnoreCase))
                throw new FormatException($"Expected {key} = {expected}.");
        }
        Check("CENTER_NAME", "EARTH");
        Check("TIME_SYSTEM", "UTC");
        Check("REF_FRAME", "TEME");
        Check("MEAN_ELEMENT_THEORY", "SGP4");
        if (!DateTime.TryParseExact(Read("EPOCH"), new[] { "yyyy-MM-dd'T'HH:mm:ss", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF",
            "yyyy-MM-dd'T'HH:mm:ssK", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK" }, Inv,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var epoch))
            throw new FormatException("Invalid UTC EPOCH.");
        if (!int.TryParse(Read("NORAD_CAT_ID"), NumberStyles.None, Inv, out int id) || id < 1 || id > 999999999)
            throw new FormatException("Invalid NORAD_CAT_ID.");
        var element = new GpElements
        {
            Name = Read("OBJECT_NAME"), Catalog = id.ToString(Inv), Epoch = epoch,
            Motion = Number("MEAN_MOTION"), Ecc = Number("ECCENTRICITY"), Inc = Number("INCLINATION"),
            Node = Number("RA_OF_ASC_NODE"), Arg = Number("ARG_OF_PERICENTER"), Anomaly = Number("MEAN_ANOMALY"),
            BStar = Read("BSTAR").Length == 0 ? 0 : Number("BSTAR")
        };
        element.Validate();
        return element;
    }
}
