using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using Unity.Mathematics;
using UnityEngine;
using Site=ScenarioData.Site;

// Value snapshot for worker forecasts. Offsets are relative to a single simulation epoch.
internal readonly struct StationRule
{
    internal readonly CoverageMask Mask;
    internal readonly int Capacity;
    private readonly double start,end;

    internal StationRule(Site site,CoverageMask global,double epoch)
    {
        Mask=site?.localMask==true ? new CoverageMask(global.Width,site.elevation) : global;
        Capacity=site?.disabled==true ? 0 : site?.Capacity ?? 1;
        start=(site?.offlineFrom ?? 0)-epoch;
        end=(site?.offlineUntil ?? 0)-epoch;
    }

    internal bool Online(double time=0) => Capacity>0 && (time<start || time>=end);
    internal bool Available(double time,double duration) => Online(time) && !(start<time+duration && end>time && start<end);
    internal bool Linked(double3 p,double3 up,double3 surface,double time=0) =>
        Online(time) && Mask.Linked(p,up,surface);
}

internal static class GroundNetwork
{
    internal static bool Valid(Site s) => s!=null && (string.IsNullOrEmpty(s.name) || ScenarioData.TextOK(s.name,32)) &&
        s.channels>=0 && s.channels<=16 && s.elevation>=0 && s.elevation<=89 &&
        s.offlineFrom>=0 && s.offlineUntil>=s.offlineFrom && s.offlineUntil<=1.1e13 &&
        s.normal?.Length==3 && Math.Abs(ScenarioSnapshot.Vec(s.normal).sqrMagnitude-1)<.001;

    internal static Site Make(string name,float lat,float lon,int channels=1,bool disabled=false)
    {
        var normal=Wgs84.SurfaceNormalRadians(lon*Mathf.Deg2Rad,lat*Mathf.Deg2Rad);
        return new Site {name=name,normal=ScenarioSnapshot.Vec(normal),channels=channels,
            localMask=true,elevation=10,disabled=disabled};
    }

    internal static readonly string[] Names={"Polar","Equatorial","Global","NASA Near Space sample","ESA Estrack near Earth","NASA DSN locations","Empty network"};
    internal static Site[] Preset(int index)
    {
        Site[] sites=index switch
        {
            0=>new[]{Make("Arctic",78,16),Make("Alaska",65,-148),Make("Antarctic",-77,166)},
            1=>new[]{Make("Ecuador",0,-78),Make("Gabon",0,10),Make("Singapore",1,104),Make("Pacific",2,-157)},
            2=>new[]{Make("Alaska",65,-148),Make("Virginia",38,-75),Make("Azores",37,-25),
                Make("South Africa",-26,28),Make("Singapore",1,104),Make("Western Australia",-29,115),
                Make("Patagonia",-53,-71),Make("Norway",78,16)},
            3=>new[]{Make("Fairbanks",64.86f,-147.85f),Make("Wallops",37.94f,-75.47f),Make("White Sands",32.54f,-106.61f),
                Make("Svalbard",78.23f,15.4f),Make("Singapore",1.35f,103.82f),Make("Hartebeesthoek",-25.89f,27.69f),
                Make("Santiago",-33.15f,-70.67f),Make("Dongara",-29.05f,115.35f),Make("TrollSat",-72.01f,2.54f)},
            4=>new[]{Make("Kourou",5.25f,-52.8f),Make("Kiruna",67.86f,20.96f),Make("Santa Maria",36.99f,-25.14f)},
            5=>new[]{Make("Goldstone",35.43f,-116.89f,1,true),Make("Madrid",40.43f,-4.25f,1,true),
                Make("Canberra",-35.4f,148.98f,1,true)},
            6=>Array.Empty<Site>(),
            _=>throw new ArgumentOutOfRangeException(nameof(index))
        };
        for(int i=0;i<sites.Length;i++) sites[i].id=i+1;
        return sites;
    }

    internal static string Folder => Path.Combine(Application.persistentDataPath,"GroundNetworks");

    internal static void Validate(Site[] sites)
    {
        if (sites==null || sites.Length>64) throw new InvalidDataException("A network supports up to 64 stations.");
        var ids=new HashSet<int>();
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var positions=new List<Vector3>();
        foreach(var s in sites)
        {
            if (!Valid(s) || s.id<=0 || s.id>=100000000 || !ids.Add(s.id) ||
                !names.Add(string.IsNullOrEmpty(s.name) ? $"GS{s.id:00}" : s.name.Trim()))
                throw new InvalidDataException("Invalid or duplicate station name, ID or settings.");
            var pos=ScenarioSnapshot.Vec(s.normal).normalized;
            if (positions.Any(v=>(v-pos).sqrMagnitude<1e-10f)) throw new InvalidDataException("Duplicate station location.");
            positions.Add(pos);
        }
    }

    internal static void Save(string folder,string name,Site[] sites)
    {
        Validate(sites);
        if (string.IsNullOrWhiteSpace(name) || name.Length>32 || name.Any(c=>!char.IsLetterOrDigit(c) && c!=' ' && c!='-' && c!='_'))
            throw new InvalidDataException("Use up to 32 letters, numbers, spaces, underscores or dashes.");
        Directory.CreateDirectory(folder);
        string path=ScenarioStore.Named(folder,name,".json");
        if (File.Exists(path)) throw new IOException("Name already in use. Choose a new name.");
        var portable=sites.Select(s=>{var c=s.Copy(); c.offlineFrom=c.offlineUntil=0; return c;}).ToArray();
        using var buffer=new MemoryStream();
        new DataContractJsonSerializer(typeof(Site[])).WriteObject(buffer,portable);
        using var stream=new FileStream(path,FileMode.CreateNew,FileAccess.Write);
        buffer.Position=0;
        buffer.CopyTo(stream);
    }

    internal static Site[] Read(string path)
    {
        using var stream=File.OpenRead(path);
        if (stream.Length>131072) throw new InvalidDataException("Network file exceeds 128 KB.");
        var sites=(Site[])new DataContractJsonSerializer(typeof(Site[])).ReadObject(stream);
        Validate(sites);
        foreach(var s in sites) s.offlineFrom=s.offlineUntil=0;
        return sites;
    }
}
