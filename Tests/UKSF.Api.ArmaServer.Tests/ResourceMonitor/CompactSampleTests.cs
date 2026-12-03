using System;
using System.Linq;
using FluentAssertions;
using UKSF.Api.ArmaServer.ResourceMonitor;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.ResourceMonitor;

public class CompactSampleTests
{
    private static readonly DateTime T0 = new(2026, 12, 3, 20, 0, 0, DateTimeKind.Utc);

    public static ResourceSample Full(DateTime at, int interval = 2) =>
        new()
        {
            At = at,
            Interval = interval,
            CollectorMs = 30,
            Host = new HostSample
            {
                Cpus = 2,
                Cpu = 150,
                Cores = [100, null],
                MemTotalMiB = 1000,
                MemAvailableMiB = 400,
                SwapTotalMiB = 100,
                SwapUsedMiB = 5,
                PsiCpu = 2150,
                Tctl = 885,
                Disks =
                [
                    new DiskSample
                    {
                        Mount = "/",
                        TotalMiB = 900,
                        FreeMiB = 90,
                        ReadKiBs = 3,
                        WriteKiBs = null,
                        Temp = 338
                    }
                ],
                Nets =
                [
                    new NetSample
                    {
                        Name = "enp6s0",
                        RxKiBs = 10,
                        TxKiBs = 20
                    }
                ]
            },
            Groups =
            [
                new GroupSample
                {
                    Name = "arc",
                    Kind = GroupKinds.Vm,
                    Cpu = 400,
                    MemMiB = 16000,
                    VcpuAllocated = 8,
                    MemAllocatedMiB = 16384
                },
                new GroupSample
                {
                    Name = "uksf-games",
                    Kind = GroupKinds.Vm,
                    Stopped = true
                }
            ],
            Arma =
            [
                new ArmaSample
                {
                    Series = "gs:1",
                    Label = "Main",
                    Run = "op",
                    Managed = true,
                    Role = ArmaRoles.Server,
                    Pid = 100,
                    Started = T0.AddHours(-1),
                    Cpu = 120,
                    RssMiB = 9000,
                    MainThread = 95,
                    BusiestOther = 20,
                    BusiestOtherName = "Job#1",
                    Players = 31,
                    State = "running"
                }
            ],
            Processes = Enumerable.Range(1, 30)
                                  .Select(pid => new ProcessSample
                                      {
                                          Pid = pid,
                                          Name = $"p{pid}",
                                          Cpu = pid,
                                          RssMiB = 100 - pid,
                                          State = 'S',
                                          Group = "other"
                                      }
                                  )
                                  .Append(
                                      new ProcessSample
                                      {
                                          Pid = 100,
                                          Name = "rvMain",
                                          Cpu = 120,
                                          RssMiB = 9000,
                                          State = 'S',
                                          Group = "arma"
                                      }
                                  )
                                  .Append(
                                      new ProcessSample
                                      {
                                          Pid = 99,
                                          Name = "stuck",
                                          Cpu = 0,
                                          RssMiB = 1,
                                          State = 'D',
                                          Blocked = "kworker +1",
                                          Group = "other"
                                      }
                                  )
                                  .ToList()
        };

    [Fact]
    public void A_sample_round_trips_and_keeps_only_the_processes_that_matter()
    {
        var sample = Full(T0);

        var restored = CompactSample.FromBson(CompactSample.ToBson(sample));

        restored.Should().BeEquivalentTo(sample, options => options.Excluding(item => item.Processes).Excluding(item => item.Alerts));
        restored.Processes.Select(process => process.Pid).Should().BeEquivalentTo([100, 30, 29, 28, 27, 26, 25, 24, 23, 22, 1, 2, 3, 4, 99]);
        restored.Processes.Single(process => process.Pid == 99).Should().BeEquivalentTo(new { State = 'D', Blocked = "kworker +1" });
    }

    [Fact]
    public void Names_are_stored_once_in_the_key_table()
    {
        var document = CompactSample.ToBson(Full(T0));

        document["k"].AsBsonArray.Select(key => key.AsString).Should().OnlyHaveUniqueItems().And.Contain(["other", "arma", "Main"]);
        document["p"][0].AsBsonArray[6].AsInt32.Should().Be(document["k"].AsBsonArray.Select(key => key.AsString).ToList().IndexOf("other"));
    }
}
