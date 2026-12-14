using UKSF.Api.Core.Models;

namespace UKSF.Api.ArmaServer.Models;

public class DomainTerrain : MongoObject
{
    public string Name { get; set; }
    public string DisplayName { get; set; }
    public double WorldSize { get; set; }
    public TerrainGrid Grid { get; set; }
    public List<TerrainPlace> Places { get; set; } = [];
    public string SourceFile { get; set; }
}

public record TerrainPlace(string Name, string Type, double X, double Y, double Radius);

public record TerrainGrid(double OffsetX, double OffsetY, double StepX, double StepY, int DigitsX, int DigitsY);
