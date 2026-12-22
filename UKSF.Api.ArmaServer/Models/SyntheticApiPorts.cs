namespace UKSF.Api.ArmaServer.Models;

public static class SyntheticApiPorts
{
    public const int GameDataExport = 3303;

    public static bool IsSynthetic(int apiPort) => apiPort == GameDataExport;
}
