namespace UKSF.Api.ArmaServer.Telemetry.Statistics;

public sealed record TelemetryIdentity(long Time, string Class, string Side, string Name, string Uid, bool Captive);

public sealed record TelemetrySeat(string Unit, string Vehicle, string Role, long From, long To);

public sealed record TelemetryControl(string Player, string Controlled, int Mode, long From, long To, int Rtt);

public sealed record TelemetryShot(
    int Producer,
    string Shooter,
    string Weapon,
    string Magazine,
    string Ammo,
    double[] Origin,
    string Controller,
    long Time,
    int Rtt
);

public sealed record TelemetryClass(string Root, string Category, string Extra);

public sealed class TelemetryRun
{
    public const int ControlMode = 1;
    private const int ManPoseFields = 16;
    public const long WoundWindow = 10_000;
    public const long AssistWindow = 300_000;

    private readonly Dictionary<string, List<TelemetryIdentity>> _identities = [];

    public TelemetryRun(IEnumerable<TelemetryRow> rows)
    {
        var kept = new List<TelemetryRow>();
        var order = 0;
        foreach (var row in rows)
        {
            row.Order = order++;
            Producers.Add(row.Producer);
            if (row.Producer == 1)
            {
                SawServer = true;
                if (row.Time >= LastServerTime) LastServerTime = row.Time;
                if (row.Kind == 20) ServerEnded = true;
            }

            if (row.Kind == 0)
            {
                var man = row.Fields.Length >= ManPoseFields;
                if (man) Men.Add(row.Id(0));
                if (row.Id(0).Length > 0) Samples.Add(Pose(row, man));
                continue;
            }

            if (row.Kind == 12 && row.Id(0).Length > 0) Samples.Add(Claim(row));
            kept.Add(row);
        }

        Rows = kept.OrderBy(x => x.Time).ThenBy(x => x.Order).ToList();
        var openSeats = new Dictionary<string, (string Vehicle, string Role, long From)>();
        var openControls = new Dictionary<string, (string Controlled, int Mode, long From, int Rtt)>();
        foreach (var row in Rows)
        {
            switch (row.Kind)
            {
                case 1:
                    Shots[(row.Producer, (long)row.Number(1))] = new TelemetryShot(
                        row.Producer,
                        row.Id(0),
                        row.Text(2),
                        row.Text(5),
                        row.Text(6),
                        [row.Number(7), row.Number(8), row.Number(9)],
                        row.Id(13),
                        row.Time,
                        row.Rtt
                    ); break;
                case 4: CloseSeat(openSeats, row.Id(0), row.Time); break;
                case 9:
                    CloseSeat(openSeats, row.Id(0), row.Time);
                    openSeats[row.Id(0)] = (row.Id(1), row.Text(2), row.Time);
                    Men.Add(row.Id(0));
                    Vehicles.Add(row.Id(1));
                    break;
                case 10: CloseSeat(openSeats, row.Id(0), row.Time); break;
                case 14: AddIdentity(row); break;
                case 25: Classes[row.Text(0)] = new TelemetryClass(row.Text(1), row.Text(3), row.Text(4)); break;
                case 28:
                    if (openControls.Remove(row.Id(0), out var open))
                        Controls.Add(new TelemetryControl(row.Id(0), open.Controlled, open.Mode, open.From, row.Time, open.Rtt + row.Rtt));
                    if (row.Number(2) > 0) openControls[row.Id(0)] = (row.Id(1), (int)row.Number(2), row.Time, row.Rtt);
                    break;
            }
        }

        foreach (var (unit, seat) in openSeats) Seats.Add(new TelemetrySeat(unit, seat.Vehicle, seat.Role, seat.From, long.MaxValue));
        foreach (var (player, control) in openControls)
            Controls.Add(new TelemetryControl(player, control.Controlled, control.Mode, control.From, long.MaxValue, control.Rtt));
    }

    public IReadOnlyList<TelemetryRow> Rows { get; }
    internal List<PoseSample> Samples { get; } = [];
    internal HashSet<int> Producers { get; } = [];
    internal bool SawServer { get; private set; }
    internal bool ServerEnded { get; private set; }
    internal long LastServerTime { get; private set; }
    public HashSet<string> Men { get; } = [];
    public HashSet<string> Vehicles { get; } = [];
    public Dictionary<(int Producer, long Seq), TelemetryShot> Shots { get; } = [];
    public Dictionary<string, TelemetryClass> Classes { get; } = [];
    public List<TelemetrySeat> Seats { get; } = [];
    public List<TelemetryControl> Controls { get; } = [];

    public TelemetryIdentity Identity(string id, long time)
    {
        if (id.Length == 0 || !_identities.TryGetValue(id, out var list)) return null;
        return list.LastOrDefault(x => x.Time <= time) ?? list[0];
    }

    public string Uid(string id, long time) => Identity(id, time)?.Uid is { Length: > 0 } uid ? uid : null;

    public string TargetType(string id) =>
        Men.Contains(id) ? "infantry" :
        IsVehicle(id)    ? "vehicle" : null;

    public bool IsVehicle(string id) =>
        !Men.Contains(id) &&
        (Vehicles.Contains(id) ||
         (_identities.TryGetValue(id, out var list) &&
          list.Any(x => Classes.TryGetValue(x.Class, out var facts) &&
                        double.TryParse(facts.Extra, System.Globalization.CultureInfo.InvariantCulture, out var fuel) &&
                        fuel > 0
          )));

    public TelemetrySeat SeatAt(string unit, long time) => Seats.LastOrDefault(x => x.Unit == unit && x.From <= time && time < x.To);

    public TelemetrySeat SeatCovering(string unit, long time) => Seats.LastOrDefault(x => x.Unit == unit && x.From <= time && time <= x.To);

    public string DriverAt(string vehicle, long time) =>
        Seats.LastOrDefault(x => x.Vehicle == vehicle && x.Role == "driver" && x.From <= time && time < x.To)?.Unit;

    public string DriverCovering(string vehicle, long time) =>
        Seats.LastOrDefault(x => x.Vehicle == vehicle && x.Role == "driver" && x.From <= time && time <= x.To)?.Unit;

    public TelemetryControl ControlOf(string controlled, long time, int rtt, Func<int, bool> mode)
    {
        var covering = Covering(controlled, time, rtt, mode);
        return covering.Select(x => x.Player).Distinct().Count() == 1 ? covering[0] : null;
    }

    public bool ControlAmbiguous(string controlled, long time, int rtt, Func<int, bool> mode) =>
        Covering(controlled, time, rtt, mode).Select(x => x.Player).Distinct().Count() > 1;

    private List<TelemetryControl> Covering(string controlled, long time, int rtt, Func<int, bool> mode) =>
        Controls.Where(x => x.Controlled == controlled && mode(x.Mode) && Covers(x, time, rtt)).ToList();

    private static bool Covers(TelemetryControl control, long time, int rtt)
    {
        if (time < control.From - control.Rtt - rtt) return false;
        if (control.To == long.MaxValue) return true;
        return time <= control.To + control.Rtt + rtt;
    }

    private static PoseSample Pose(TelemetryRow row, bool man) =>
        new(
            row.Id(0),
            row.Time,
            row.Producer,
            row.Number(1),
            row.Number(2),
            row.Number(3),
            row.Order,
            false,
            man,
            man && (row.Number(12) != 0 || row.Number(13) != 0 || row.Number(14) != 0)
        );

    private static PoseSample Claim(TelemetryRow row) => new(row.Id(0), row.Time, row.Producer, 0, 0, 0, row.Order, true, false, false);

    public bool UnderZeus(string unit, long time, int rtt) => ControlOf(unit, time, rtt, mode => mode == ControlMode) is not null;

    public string ClassExtra(string id, long time) =>
        Identity(id, time) is { } identity && Classes.TryGetValue(identity.Class, out var facts) ? facts.Extra : "";

    private void AddIdentity(TelemetryRow row)
    {
        var identity = new TelemetryIdentity(row.Time, row.Text(1), row.Text(2), row.Text(4), row.Text(5), row.Text(7) == "1");
        if (!_identities.TryGetValue(row.Id(0), out var list)) _identities[row.Id(0)] = list = [];
        list.Add(identity);
        if (identity.Name.Length > 0) Men.Add(row.Id(0));
    }

    private void CloseSeat(Dictionary<string, (string Vehicle, string Role, long From)> open, string unit, long time)
    {
        if (open.Remove(unit, out var seat)) Seats.Add(new TelemetrySeat(unit, seat.Vehicle, seat.Role, seat.From, time));
    }
}
