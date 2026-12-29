namespace UKSF.Api.ArmaServer.Telemetry.Statistics;

public sealed record TelemetryIdentity(long Time, string Class, string Side, string Name, string Uid, bool Captive, int Producer);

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
    int Rtt,
    string Uav
);

public sealed record TelemetryClass(string Root, string Category, string Extra);

public sealed class TelemetryRun
{
    public const int ControlMode = 1;
    private const int ManPoseFields = 16;

    private readonly Dictionary<string, List<TelemetryIdentity>> _identities = [];
    private readonly Dictionary<string, List<(long Time, int Producer, int Order)>> _claims = [];
    private readonly Dictionary<string, int> _entities = [];
    private string[] _names = [];

    public TelemetryRun(IEnumerable<TelemetryRow> rows) : this(One(rows)) { }

    public TelemetryRun(IReadOnlyList<Func<IEnumerable<TelemetryRow>>> readers)
    {
        var kept = new List<TelemetryRow>();
        var order = 0;
        foreach (var read in readers)
        {
            foreach (var row in read())
            {
                row.Order = order++;
                Note(row);
                if (row.Kind == 0)
                {
                    var id = row.Id(0);
                    var man = row.Fields.Length >= ManPoseFields;
                    if (man) Men.Add(id);
                    if (id.Length > 0) Samples.Add(Pose(row, man, Index(id), row.Order));
                    continue;
                }

                if (row.Kind == 12 && row.Id(0).Length > 0)
                {
                    Samples.Add(Claim(row, Index(row.Id(0)), row.Order));
                }

                kept.Add(row);
            }
        }

        _names = new string[_entities.Count];
        foreach (var (name, index) in _entities) _names[index] = name;

        Rows = kept.OrderBy(x => x.Time).ThenBy(x => x.Order).ToList();
        var openSeats = new Dictionary<string, (string Vehicle, string Role, long From)>();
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
                        row.Rtt,
                        row.Id(14)
                    ); break;
                case 4: CloseSeat(openSeats, row.Id(0), row.Time); break;
                case 9:
                    CloseSeat(openSeats, row.Id(0), row.Time);
                    openSeats[row.Id(0)] = (row.Id(1), row.Text(2), row.Time);
                    Men.Add(row.Id(0));
                    Vehicles.Add(row.Id(1));
                    break;
                case 10 or 29: CloseSeat(openSeats, row.Id(0), row.Time); break;
                case 14:       AddIdentity(row); break;
                case 25:       Classes[row.Text(0)] = new TelemetryClass(row.Text(1), row.Text(3), row.Text(4)); break;
            }
        }

        foreach (var (unit, seat) in openSeats) Seats.Add(new TelemetrySeat(unit, seat.Vehicle, seat.Role, seat.From, long.MaxValue));
        Controls.AddRange(TelemetryControls.Read(Rows));
    }

    public IReadOnlyList<TelemetryRow> Rows { get; }
    internal List<PoseSample> Samples { get; private set; } = [];
    internal string NameOf(int entity) => _names[entity];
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
        var end = list.FindLastIndex(x => x.Time <= time);
        if (end < 0) return list[0];
        for (var index = end; index >= 0; index--)
        {
            var identity = list[index];
            if (identity.Uid.Length > 0) return identity;
            if (Owner(id, identity.Time) == identity.Producer) return identity;
        }

        return list[end];
    }

    public string Uid(string id, long time) => Identity(id, time)?.Uid is { Length: > 0 } uid ? uid : null;

    public string TargetType(string id) =>
        Men.Contains(id) ? "infantry" :
        IsVehicle(id)    ? "vehicle" :
        IsStructure(id)  ? "structure" : null;

    private bool IsStructure(string id) =>
        _identities.TryGetValue(id, out var list) && list.Any(x => Classes.TryGetValue(x.Class, out var facts) && facts.Extra == "structure");

    public bool IsVehicle(string id) =>
        !Men.Contains(id) &&
        (Vehicles.Contains(id) ||
         (_identities.TryGetValue(id, out var list) &&
          list.Any(x => Classes.TryGetValue(x.Class, out var facts) &&
                        facts.Root == "CfgVehicles" &&
                        double.TryParse(facts.Extra, System.Globalization.CultureInfo.InvariantCulture, out _)
          )));

    public TelemetrySeat SeatAt(string unit, long time) => Seats.LastOrDefault(x => x.Unit == unit && x.From <= time && time < x.To);

    public string VehicleHolding(string unit, long time) => Seats.LastOrDefault(x => x.Unit == unit && x.From <= time && time <= x.To)?.Vehicle;

    public string LatestDriver(string vehicle, long time, long leftWithin) =>
        Crew(vehicle, time, leftWithin).Where(x => x.Role == "driver").MaxBy(x => x.From)?.Unit;

    public IEnumerable<TelemetrySeat> Crew(string vehicle, long time, long leftWithin) =>
        Seats.Where(x => x.Vehicle == vehicle && x.From <= time && time - leftWithin <= x.To);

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

    private static IReadOnlyList<Func<IEnumerable<TelemetryRow>>> One(IEnumerable<TelemetryRow> rows)
    {
        var materialized = rows as IList<TelemetryRow> ?? rows.ToList();
        return [() => materialized];
    }

    private void Note(TelemetryRow row)
    {
        if (row.Kind == 12 && row.Id(0).Length > 0)
        {
            if (!_claims.TryGetValue(row.Id(0), out var claims)) _claims[row.Id(0)] = claims = [];
            claims.Add((row.Time, row.Producer, row.Order));
        }

        Producers.Add(row.Producer);
        if (row.Producer != 1) return;
        SawServer = true;
        if (row.Time >= LastServerTime) LastServerTime = row.Time;
        if (row.Kind == 20) ServerEnded = true;
    }

    private int Index(string name)
    {
        if (!_entities.TryGetValue(name, out var index)) _entities[name] = index = _entities.Count;
        return index;
    }

    private static PoseSample Pose(TelemetryRow row, bool man, int entity, int order) =>
        new(entity, row.Time, row.Producer, row.Number(1), row.Number(2), row.Number(3), order, false, man);

    private static PoseSample Claim(TelemetryRow row, int entity, int order) => new(entity, row.Time, row.Producer, 0, 0, 0, order, true, false);

    public bool UnderZeus(string unit, long time, int rtt) => ControlOf(unit, time, rtt, mode => mode == ControlMode) is not null;

    public string ClassExtra(string id, long time) =>
        Identity(id, time) is { } identity && Classes.TryGetValue(identity.Class, out var facts) ? facts.Extra : "";

    private void AddIdentity(TelemetryRow row)
    {
        var identity = new TelemetryIdentity(row.Time, row.Text(1), row.Text(2), row.Text(4), row.Text(5), row.Text(7) == "1", row.Producer);
        if (!_identities.TryGetValue(row.Id(0), out var list)) _identities[row.Id(0)] = list = [];
        list.Add(identity);
        if (identity.Name.Length > 0) Men.Add(row.Id(0));
    }

    private int? Owner(string id, long time)
    {
        if (!_claims.TryGetValue(id, out var claims)) return null;
        (long Time, int Producer, int Order)? best = null;
        foreach (var claim in claims)
        {
            if (claim.Time > time) continue;
            if (best is null || claim.Time > best.Value.Time || (claim.Time == best.Value.Time && claim.Order > best.Value.Order)) best = claim;
        }

        return best?.Producer;
    }

    private void CloseSeat(Dictionary<string, (string Vehicle, string Role, long From)> open, string unit, long time)
    {
        if (open.Remove(unit, out var seat)) Seats.Add(new TelemetrySeat(unit, seat.Vehicle, seat.Role, seat.From, time));
    }
}
