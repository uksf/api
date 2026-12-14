using System.Globalization;
using UKSF.Api.ArmaServer.Models;

namespace UKSF.Api.ArmaServer.Services;

public static class MissionAoGrid
{
    public static WorldPoint CellCentre(TerrainGrid grid, double worldSize, string digits)
    {
        var half = digits.Length / 2;
        if (!int.TryParse(digits[..half], NumberStyles.None, CultureInfo.InvariantCulture, out var easting) ||
            !int.TryParse(digits[half..], NumberStyles.None, CultureInfo.InvariantCulture, out var northing))
        {
            return null;
        }

        var cellX = grid.StepX * Math.Pow(10, grid.DigitsX - half);
        var cellY = -grid.StepY * Math.Pow(10, grid.DigitsY - half);
        return new WorldPoint(grid.OffsetX + (easting + 0.5) * cellX, worldSize - grid.OffsetY + (northing + 0.5) * cellY);
    }
}
