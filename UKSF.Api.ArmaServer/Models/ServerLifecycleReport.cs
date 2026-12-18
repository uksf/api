namespace UKSF.Api.ArmaServer.Models;

public class ServerLifecyclePhase
{
    public string Goal { get; set; } = "";
    public string Phase { get; set; } = "";
    public DateTime At { get; set; }
}

public class ServerLifecycleProducer
{
    public int Id { get; set; }
    public string Role { get; set; } = "";
    public string Seal { get; set; } = "";
    public DateTime At { get; set; }
}
