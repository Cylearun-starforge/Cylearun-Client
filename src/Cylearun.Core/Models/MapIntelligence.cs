namespace Cylearun.Core.Models;

public sealed class MapIntelligence
{
    public string Author { get; set; } = "";
    public string Briefing { get; set; } = "";
    public List<MapLandmark> Landmarks { get; set; } = new();
}

public sealed class MapLandmark
{
    public string Label { get; set; } = "";
    public double X { get; set; } = double.NaN;
    public double Y { get; set; } = double.NaN;
}
