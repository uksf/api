namespace UKSF.Api.ArmaServer.Models;

public enum MissionAoSource
{
    MissionMarker = 0,
    WarnoGrid = 1,
    WarnoPlace = 2,
    MissionPlayerStart = 3,
    Terrain = 4,
    SameOperation = 5
}

public class MissionAo
{
    public string Name { get; set; }
    public double X { get; set; }
    public double Y { get; set; }
    public double? Radius { get; set; }
    public string Terrain { get; set; }
    public string Grid { get; set; }
    public double? WorldSize { get; set; }
    public MissionAoSource Source { get; set; }
    public DateTime ComputedAt { get; set; }
}
