using System.Globalization;
using UKSF.Api.ArmaServer.Models;

namespace UKSF.Api.ArmaServer.Services;

public static class MissionAoGrid
{
    public static string Reference(TerrainGrid grid, double worldSize, double x, double y)
    {
        if (grid is null)
        {
            return null;
        }

        var cellX = grid.StepX * Math.Pow(10, grid.DigitsX - 3);
        var cellY = -grid.StepY * Math.Pow(10, grid.DigitsY - 3);
        if (!double.IsFinite(cellX) || cellX == 0 || !double.IsFinite(cellY) || cellY == 0)
        {
            return null;
        }

        var easting = Math.Floor((x - grid.OffsetX) / cellX);
        var northing = Math.Floor((y - worldSize + grid.OffsetY) / cellY);
        if (!double.IsFinite(easting) || !double.IsFinite(northing) || easting < 0 || easting >= 1000 || northing < 0 || northing >= 1000)
        {
            return null;
        }

        return $"{easting.ToString("000", CultureInfo.InvariantCulture)} {northing.ToString("000", CultureInfo.InvariantCulture)}";
    }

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
