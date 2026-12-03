using MongoDB.Bson;

namespace UKSF.Api.ArmaServer.ResourceMonitor;

public static class CompactSample
{
    public const int TopByCpu = 10;
    public const int TopByMemory = 5;

    public static IEnumerable<ProcessSample> StoredProcesses(ResourceSample sample)
    {
        var keep = sample.Processes.OrderByDescending(process => process.Cpu ?? 0).Take(TopByCpu).ToHashSet();
        keep.UnionWith(sample.Processes.OrderByDescending(process => process.RssMiB).Take(TopByMemory));
        keep.UnionWith(sample.Processes.Where(process => process.Cpu > Thresholds.OtherProcessCentiCores || process.State == 'D' || process.Group == "arma"));
        return sample.Processes.Where(keep.Contains);
    }

    public static BsonDocument ToBson(ResourceSample sample)
    {
        var keys = new Keys();
        var host = sample.Host;
        var document = new BsonDocument
        {
            ["t"] = sample.At,
            ["i"] = sample.Interval,
            ["c"] = Value(sample.CollectorMs),
            ["h"] =
                Array(
                    host.Cpus,
                    host.Cpu,
                    host.MemTotalMiB,
                    host.MemAvailableMiB,
                    host.SwapTotalMiB,
                    host.SwapUsedMiB,
                    host.PsiCpu,
                    host.PsiMemory,
                    host.PsiIo,
                    host.Tctl
                ),
            ["hc"] = new BsonArray(host.Cores.Select(Value)),
            ["d"] = new BsonArray(host.Disks.Select(disk => Array(keys.Of(disk.Mount), disk.TotalMiB, disk.FreeMiB, disk.ReadKiBs, disk.WriteKiBs, disk.Temp))),
            ["n"] = new BsonArray(host.Nets.Select(net => Array(keys.Of(net.Name), net.RxKiBs, net.TxKiBs))),
            ["g"] = new BsonArray(
                sample.Groups.Select(group => Array(
                                         keys.Of(group.Name),
                                         keys.Of(group.Kind),
                                         group.Cpu,
                                         group.MemMiB,
                                         group.ReadKiBs,
                                         group.WriteKiBs,
                                         group.Tasks,
                                         group.VcpuAllocated,
                                         group.MemAllocatedMiB,
                                         group.Stopped ? 1 : 0
                                     )
                )
            ),
            ["a"] = new BsonArray(
                sample.Arma.Select(arma =>
                    {
                        var row = Array(
                            keys.Of(arma.Series),
                            keys.Of(arma.Label),
                            keys.Of(arma.Run),
                            arma.Managed ? 1 : 0,
                            keys.Of(arma.Role),
                            arma.Pid,
                            null,
                            arma.Cpu,
                            arma.RssMiB,
                            arma.MainThread,
                            arma.BusiestOther,
                            keys.Of(arma.BusiestOtherName),
                            arma.Players,
                            keys.Of(arma.State)
                        );
                        row[6] = new BsonInt64(new DateTimeOffset(DateTime.SpecifyKind(arma.Started, DateTimeKind.Utc)).ToUnixTimeMilliseconds());
                        return row;
                    }
                )
            ),
            ["p"] = new BsonArray(
                StoredProcesses(sample)
                    .Select(process => Array(
                                process.Pid,
                                keys.Of(process.Name),
                                process.Cpu,
                                process.RssMiB,
                                process.State,
                                keys.Of(process.Blocked),
                                keys.Of(process.Group)
                            )
                    )
            )
        };
        document["k"] = new BsonArray(keys.All);
        return document;
    }

    public static ResourceSample FromBson(BsonDocument document)
    {
        var keys = document["k"].AsBsonArray.Select(key => key.AsString).ToList();
        string Key(BsonValue value) => value.IsBsonNull ? null : keys[value.AsInt32];
        var h = document["h"].AsBsonArray;
        return new ResourceSample
        {
            At = document["t"].ToUniversalTime(),
            Interval = document["i"].AsInt32,
            CollectorMs = Int(document["c"]),
            Host = new HostSample
            {
                Cpus = h[0].AsInt32,
                Cpu = Int(h[1]),
                MemTotalMiB = h[2].AsInt32,
                MemAvailableMiB = h[3].AsInt32,
                SwapTotalMiB = h[4].AsInt32,
                SwapUsedMiB = h[5].AsInt32,
                PsiCpu = Int(h[6]),
                PsiMemory = Int(h[7]),
                PsiIo = Int(h[8]),
                Tctl = Int(h[9]),
                Cores = document["hc"].AsBsonArray.Select(Int).ToList(),
                Disks = Rows(document, "d")
                    .Select(row => new DiskSample
                        {
                            Mount = Key(row[0]),
                            TotalMiB = Int(row[1]),
                            FreeMiB = Int(row[2]),
                            ReadKiBs = Int(row[3]),
                            WriteKiBs = Int(row[4]),
                            Temp = Int(row[5])
                        }
                    )
                    .ToList(),
                Nets = Rows(document, "n")
                    .Select(row => new NetSample
                        {
                            Name = Key(row[0]),
                            RxKiBs = Int(row[1]),
                            TxKiBs = Int(row[2])
                        }
                    )
                    .ToList()
            },
            Groups = Rows(document, "g")
                .Select(row => new GroupSample
                    {
                        Name = Key(row[0]),
                        Kind = Key(row[1]),
                        Cpu = Int(row[2]),
                        MemMiB = Int(row[3]),
                        ReadKiBs = Int(row[4]),
                        WriteKiBs = Int(row[5]),
                        Tasks = Int(row[6]),
                        VcpuAllocated = Int(row[7]),
                        MemAllocatedMiB = Int(row[8]),
                        Stopped = row[9].AsInt32 == 1
                    }
                )
                .ToList(),
            Arma = Rows(document, "a")
                .Select(row => new ArmaSample
                    {
                        Series = Key(row[0]),
                        Label = Key(row[1]),
                        Run = Key(row[2]),
                        Managed = row[3].AsInt32 == 1,
                        Role = Key(row[4]),
                        Pid = row[5].AsInt32,
                        Started = DateTimeOffset.FromUnixTimeMilliseconds(row[6].AsInt64).UtcDateTime,
                        Cpu = Int(row[7]),
                        RssMiB = row[8].AsInt32,
                        MainThread = Int(row[9]),
                        BusiestOther = Int(row[10]),
                        BusiestOtherName = Key(row[11]),
                        Players = Int(row[12]),
                        State = Key(row[13])
                    }
                )
                .ToList(),
            Processes = Rows(document, "p")
                .Select(row => new ProcessSample
                    {
                        Pid = row[0].AsInt32,
                        Name = Key(row[1]),
                        Cpu = Int(row[2]),
                        RssMiB = row[3].AsInt32,
                        State = (char)row[4].AsInt32,
                        Blocked = Key(row[5]),
                        Group = Key(row[6])
                    }
                )
                .ToList()
        };
    }

    private static IEnumerable<BsonArray> Rows(BsonDocument document, string field) => document[field].AsBsonArray.Select(row => row.AsBsonArray);

    private static int? Int(BsonValue value) => value.IsBsonNull ? null : value.AsInt32;

    private static BsonValue Value(int? value) => value is { } number ? new BsonInt32(number) : BsonNull.Value;

    private static BsonArray Array(params int?[] values) => new(values.Select(Value));

    private sealed class Keys
    {
        private readonly Dictionary<string, int> _indexes = [];

        public List<string> All { get; } = [];

        public int? Of(string value)
        {
            if (value is null)
            {
                return null;
            }

            if (!_indexes.TryGetValue(value, out var index))
            {
                index = All.Count;
                _indexes[value] = index;
                All.Add(value);
            }

            return index;
        }
    }
}
