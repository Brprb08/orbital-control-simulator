using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Xml;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("ScenarioTests")]

internal sealed class ScenarioStore
{
    private const int Limit = 16 * 1024 * 1024;
    internal readonly string Saves, Auto, Exchange;

    internal ScenarioStore(string root, bool editor)
    {

        root = Path.GetFullPath(root);
        Saves = Path.Combine(root, "Saves");
        Auto = Path.Combine(root, editor ? "EditorAutosaves" : "Autosaves");
        Exchange = Path.Combine(root, "Import-Export");
    }

    internal void Prepare()
    {
        var legacy = Path.Combine(Path.GetDirectoryName(Exchange), "Exchange");
        if (!Directory.Exists(Exchange) && Directory.Exists(legacy)) Directory.Move(legacy, Exchange);
        foreach (var dir in new[] { Saves, Auto, Exchange })
        {
            Directory.CreateDirectory(dir);
            foreach (var file in Directory.GetFiles(dir,"*.writing"))
                if (DateTime.UtcNow - File.GetLastWriteTimeUtc(file) > TimeSpan.FromDays(1))
                    try { File.Delete(file); } catch (IOException) { }
        }
    }

    internal static string Named(string dir, string name, string extension)
    {
        name = name.Trim();
        if (!ScenarioData.TextOK(name,60) || name.EndsWith(".") ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.IndexOfAny("\\/:*?\"|".ToCharArray()) >= 0 ||
            System.Text.RegularExpressions.Regex.IsMatch(name, @"^(CON|PRN|AUX|NUL|COM\d|LPT\d)(\.|$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            throw new InvalidDataException("Choose a valid file name up to 60 characters.");
        return Path.Combine(dir,name+extension);
    }

    internal string NewSavePath(string name)
    {
        string path = Named(Saves,name,".orbit");
        if (File.Exists(path) || File.Exists(path+".bak")) throw new IOException("Name already in use.");
        return path;
    }

    internal string[] Files(string dir) => Directory.GetFiles(dir,dir == Exchange ? "*.json" : "*.orbit")
        .OrderByDescending(File.GetLastWriteTimeUtc).ToArray();

    internal string Latest() => Files(Saves).Concat(Files(Auto)).OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();

    internal void Trim(int slots)
    {
        foreach (var path in Directory.GetFiles(Auto,"Slot-*.orbit"))
            if (int.TryParse(Path.GetFileNameWithoutExtension(path).Substring(5),out int slot) && slot > slots)
                File.Delete(path);
    }

    internal string Automatic(int slots)
    {
        Trim(slots);
        return Enumerable.Range(1,slots).Select(i => Path.Combine(Auto,$"Slot-{i}.orbit"))
            .OrderBy(File.GetLastWriteTimeUtc).First();
    }

    internal sealed class Result
    {
        internal ScenarioData Data;
        internal List<string> Issues;
    }

    private static DataContractJsonSerializer Codec() => new(typeof(ScenarioData),
        new DataContractJsonSerializerSettings { MaxItemsInObjectGraph = 600000 });

    private static byte[] Json(ScenarioData data, bool pretty)
    {
        using var buffer = new MemoryStream();
        void Serialize(bool indent)
        {
            using var writer = JsonReaderWriterFactory.CreateJsonWriter(buffer, Encoding.UTF8, false, indent, "  ");
            Codec().WriteObject(writer,data);
            writer.Flush();
        }
        Serialize(pretty);
        // A fleet that fits in a save should also fit in a JSON export.
        if (pretty && buffer.Length > Limit)
        {
            buffer.SetLength(0);
            Serialize(false);
        }
        if (buffer.Length > Limit) throw new InvalidDataException("Scenario exceeds the file limit.");
        return buffer.ToArray();
    }

    private static readonly uint[] Table = Enumerable.Range(0,256).Select(i =>
    {
        uint v = (uint)i;
        for (int j=0;j<8;j++) v = (v >> 1) ^ ((v & 1) == 0 ? 0u : 0xedb88320u);
        return v;
    }).ToArray();

    private static byte[] Inflate(byte[] file)
    {
        if (file.Length < 18) throw new InvalidDataException("Truncated save.");
        using var input = new GZipStream(new MemoryStream(file), CompressionMode.Decompress);
        using var output = new MemoryStream();
        var buffer = new byte[32768];
        int n;
        uint crc = uint.MaxValue;
        while ((n = input.Read(buffer,0,buffer.Length)) > 0)
        {
            if (output.Length+n > Limit) throw new InvalidDataException("Decompressed scenario exceeds 16 MiB.");
            for (int i=0;i<n;i++) crc = Table[(crc ^ buffer[i]) & 255] ^ (crc >> 8);
            output.Write(buffer,0,n);
        }
        // Some Mono versions silently accept missing gzip trailers.
        using var trailer = new BinaryReader(new MemoryStream(file,file.Length-8,8));
        if (~crc != trailer.ReadUInt32() || output.Length != trailer.ReadUInt32())
            throw new InvalidDataException("Save checksum mismatch.");
        return output.ToArray();
    }

    internal static Result Read(string path, bool plain = false)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length > Limit || stream.Length == 0) throw new InvalidDataException("Empty or oversized save.");
        using var reader = new BinaryReader(stream);
        var bytes = reader.ReadBytes((int)stream.Length);
        if (!plain) bytes = Inflate(bytes);
        var quotas = new XmlDictionaryReaderQuotas { MaxDepth = 24, MaxArrayLength = 180000, MaxStringContentLength = 4096 };
        using var json = JsonReaderWriterFactory.CreateJsonReader(bytes, quotas);
        var data = Codec().ReadObject(json) as ScenarioData ?? throw new InvalidDataException("Missing scenario data.");
        return new Result { Data = data, Issues = data.Validate() };
    }

    private static void Replace(string temp, string path)
    {
        if (File.Exists(path)) File.Replace(temp,path,null);
        else File.Move(temp,path);
    }

    internal static void Write(ScenarioData data, string path, bool manual = true, bool plain = false)
    {
        var issues = data.Validate();
        if (issues.Count > 0) throw new InvalidDataException("Save canceled. " + issues[0]);
        var bytes = Json(data,plain);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".writing";
        string copy = temp + ".bak.writing";
        try
        {
            using (var file = new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                if (plain) file.Write(bytes,0,bytes.Length);
                else using (var zip = new GZipStream(file,CompressionLevel.Fastest,true)) zip.Write(bytes,0,bytes.Length);
                file.Flush(true);
            }
            var check = Read(temp,plain);
            if (check.Issues.Count != 0 || check.Data.satellites.Length != data.satellites.Length)
                throw new InvalidDataException("Save verification failed.");
            if (manual && !plain && File.Exists(path))
            {
                bool valid;
                try { valid = Read(path).Issues.Count == 0; }
                catch (Exception) { valid = false; }
                if (valid || (!File.Exists(path+".bak") && new FileInfo(path).Length <= Limit))
                {
                    File.Copy(path,copy);
                    Replace(copy,path+".bak");
                }
            }
            Replace(temp,path);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
            if (File.Exists(copy)) File.Delete(copy);
        }
    }
}
