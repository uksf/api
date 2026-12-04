using System;
using System.Linq;
using FluentAssertions;
using UKSF.Api.ArmaServer.ResourceMonitor;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.ResourceMonitor;

public sealed class ResourceLinuxFactAttribute : FactAttribute
{
    public ResourceLinuxFactAttribute()
    {
        if (!OperatingSystem.IsLinux())
        {
            Skip = "Systemd scope names contain a backslash, which Windows treats as a path separator";
        }
    }
}

public sealed class HostReaderTests : IDisposable
{
    private static readonly DateTime T0 = new(2026, 12, 3, 20, 0, 0, DateTimeKind.Utc);
    private readonly FakeHost _host = new();

    public HostReaderTests()
    {
        _host.Cpu(100, 100);
        _host.Memory(8 * 1024 * 1024, 2 * 1024 * 1024, 1024 * 1024, 512 * 1024);
        _host.Write("proc/pressure/cpu", "some avg10=21.50 avg60=1.00 avg300=0.00 total=1\nfull avg10=0.00 avg60=0.00 avg300=0.00 total=0\n");
        _host.Write("proc/pressure/memory", "some avg10=0.10 avg60=0.00 avg300=0.00 total=1\n");
        _host.Write(
            "proc/self/mountinfo",
            "29 1 259:3 / / rw,relatime shared:1 - ext4 /dev/nvme1n1p3 rw\n40 29 259:1 / /data rw,relatime shared:2 - ext4 /dev/nvme0n1p1 rw\n41 29 0:5 / /boot/efi rw - vfat /dev/nvme1n1p1 rw\n"
        );
        _host.Write("proc/diskstats", " 259 3 nvme1n1p3 10 0 2048 0 5 0 4096 0 0 0 0\n 259 1 nvme0n1p1 1 0 0 0 1 0 0 0 0 0 0\n");
        _host.Write("proc/net/dev", "Inter-|\n face |\n    lo: 999 0 0 0 0 0 0 0 999 0\nenp6s0: 10240 1 0 0 0 0 0 0 20480 1\n");
        _host.Write("sys/class/hwmon/hwmon2/name", "k10temp\n");
        _host.Write("sys/class/hwmon/hwmon2/temp1_label", "Tctl\n");
        _host.Write("sys/class/hwmon/hwmon2/temp1_input", "88500\n");
        _host.Write("sys/block/nvme1n1/device/hwmon1/temp1_label", "Composite\n");
        _host.Write("sys/block/nvme1n1/device/hwmon1/temp1_input", "33850\n");
        _host.Write("cgroup/system.slice/mongod.service/cpu.stat", "usage_usec 1000000\nuser_usec 1\n");
        _host.Write("cgroup/system.slice/mongod.service/memory.current", $"{512L * 1024 * 1024}\n");
        _host.Write("cgroup/system.slice/mongod.service/io.stat", "259:0 rbytes=1024 wbytes=2048 rios=1\n259:1 rbytes=1024 wbytes=0\n");
        _host.Write("cgroup/system.slice/mongod.service/pids.current", "40\n");
        _host.Process(
            1000,
            "rvMain",
            'S',
            100,
            500,
            256,
            ["/srv/uksf/arma/dev/arma3server_x64", "-port=2302", "-profiles=/srv/rigs/altisops/main", "-name=Main"],
            "/system.slice/altisops-series.service",
            (1000, "rvMain", 'S', 60),
            (1001, "Job#1", 'D', 40)
        );
    }

    public void Dispose() => _host.Dispose();

    private HostReader Reader() => new(_host.Roots, mount => mount == "/" ? (100L * 1024 * 1024 * 1024, 10L * 1024 * 1024 * 1024) : null);

    [Fact]
    public void Reads_the_current_clock_of_each_cpu_and_leaves_a_missing_one_empty()
    {
        _host.Write("sys/devices/system/cpu/cpu0/cpufreq/scaling_cur_freq", "5431249\n");

        Reader().Read(T0).CoreKhz.Should().Equal(5431249, null);
    }

    [Fact]
    public void Reads_host_groups_vms_and_processes_from_proc_sys_and_cgroup()
    {
        var snapshot = Reader().Read(T0);

        snapshot.Cpus.Should().Be(2);
        snapshot.CpuTotal.Should().Be(new CpuTimes(200, 400));
        snapshot.MemAvailableBytes.Should().Be(2L * 1024 * 1024 * 1024);
        snapshot.PsiCpu.Should().Be(21.5);
        snapshot.PsiIo.Should().BeNull();
        snapshot.TctlMilli.Should().Be(88500);
        snapshot.Disks.Should()
                .BeEquivalentTo(
                    [
                        new RawDisk("/", "nvme1n1p3", 100L * 1024 * 1024 * 1024, 10L * 1024 * 1024 * 1024, 2048, 4096, 33850),
                        new RawDisk("/data", "nvme0n1p1", null, null, 0, 0, null)
                    ]
                );
        snapshot.Nets.Should().BeEquivalentTo([new RawNet("enp6s0", 10240, 20480)]);

        var mongod = snapshot.Groups.Single(group => group.Name == "mongod");
        mongod.Should()
        .BeEquivalentTo(
            new
            {
                UsageUsec = 1000000L,
                MemBytes = 512L * 1024 * 1024,
                ReadBytes = 2048L,
                WriteBytes = 2048L,
                Tasks = 40
            }
        );
        snapshot.Groups.Single(group => group.Name == "caddy").UsageUsec.Should().BeNull();
        snapshot.Groups.Single(group => group.Name == "uksf-games").Stopped.Should().BeTrue();

        var arma = snapshot.Processes[1000];
        arma.Started.Should().Be(FakeHost.Started(500));
        arma.RssBytes.Should().Be(256 * 4096);
        arma.Threads.Should().HaveCount(2);
        arma.InDiskSleep.Should().BeTrue();
    }

    [Fact]
    public void Two_snapshots_give_rates_and_the_busiest_thread_of_each_arma_process()
    {
        var reader = Reader();
        var first = reader.Read(T0);
        _host.Cpu(200, 200);
        _host.Write("proc/diskstats", " 259 3 nvme1n1p3 10 0 6144 0 5 0 4096 0 0 0 0\n");
        _host.Write("cgroup/system.slice/mongod.service/cpu.stat", "usage_usec 3000000\n");
        _host.Process(
            1000,
            "rvMain",
            'S',
            300,
            500,
            256,
            ["/srv/uksf/arma/dev/arma3server_x64", "-profiles=/srv/rigs/altisops/main", "-name=Main"],
            "/system.slice/altisops-series.service",
            (1000, "rvMain", 'S', 240),
            (1001, "Job#1", 'S', 60)
        );
        var second = reader.Read(T0.AddSeconds(2));
        var arma = new ArmaClassifier().Classify(second.Processes.Values, []);

        var sample = SampleBuilder.Build(first, second, arma, 2);

        sample.Host.Cpu.Should().Be(100);
        sample.Host.Cores.Should().Equal(50, 50);
        sample.Host.Disks[0].ReadKiBs.Should().Be(1024);
        sample.Groups.Single(group => group.Name == "mongod").Cpu.Should().Be(100);
        var main = sample.Arma.Single();
        main.Should()
        .BeEquivalentTo(
            new
            {
                Series = "/srv/rigs/altisops:Main",
                Label = "Main",
                Cpu = 100,
                MainThread = 90,
                BusiestOther = 10,
                BusiestOtherName = "Job#1"
            }
        );
        sample.Processes.Single(process => process.Pid == 1000).Group.Should().Be("arma");
    }

    [ResourceLinuxFact]
    public void A_vm_scope_gives_the_vm_its_allocation_and_owns_the_qemu_process()
    {
        _host.Write(@"cgroup/machine.slice/machine-qemu\x2d3\x2darc.scope/cpu.stat", "usage_usec 0\n");
        _host.Process(
            890,
            "swtpm",
            'S',
            1,
            1,
            90,
            ["/usr/bin/swtpm", "socket", "--ctrl", "type=unixio"],
            @"/machine.slice/machine-qemu\x2d3\x2darc.scope/libvirt/emulator"
        );
        _host.Process(
            900,
            "qemu-system-x86",
            'S',
            10,
            50,
            100,
            ["/usr/bin/qemu-system-x86_64", "-name", "guest=arc", "-m", "size=16777216k", "-smp", "8,sockets=8,cores=1,threads=1"],
            @"/machine.slice/machine-qemu\x2d3\x2darc.scope/libvirt/emulator"
        );
        var reader = Reader();
        var first = reader.Read(T0);
        var second = reader.Read(T0.AddSeconds(2));

        second.Groups.Single(group => group.Name == "arc")
        .Should()
        .BeEquivalentTo(
            new
            {
                Kind = GroupKinds.Vm,
                VcpuAllocated = 8,
                MemAllocatedBytes = 16L * 1024 * 1024 * 1024,
                Stopped = false
            }
        );
        SampleBuilder.Build(first, second, [], 2).Processes.Single(process => process.Pid == 900).Group.Should().Be("arc");
    }

    [Fact]
    public void The_vm_allocation_comes_from_qemu_not_from_swtpm_sharing_its_cgroup()
    {
        const string Cgroup = "/machine.slice/machine-qemu-3-arc.scope/libvirt/emulator";
        RawProcess[] processes =
        [
            new(890, "swtpm", 'S', 0, T0, 0, ["/usr/bin/swtpm", "socket"], Cgroup, []),
            new(900, "qemu-system-x86", 'S', 0, T0, 0, ["/usr/bin/qemu-system-x86_64", "-m", "size=16777216k", "-smp", "8,sockets=8"], Cgroup, [])
        ];

        ProcessReader.QemuProcess(processes, "machine-qemu-3-arc.scope").Pid.Should().Be(900);
    }

    [Fact]
    public void Group_memory_leaves_out_the_reclaimable_file_cache()
    {
        ProcessReader.MemoryWithoutCache("59559825408\n", "anon 17345896448\nfile 41224515584\nkernel 974880768\n").Should().Be(18335309824);
        ProcessReader.MemoryWithoutCache("1000\n", null).Should().Be(1000);
        ProcessReader.MemoryWithoutCache(null, "file 5\n").Should().BeNull();
    }

    [Fact]
    public void A_snapshot_older_than_two_intervals_is_not_a_baseline()
    {
        var reader = Reader();
        var first = reader.Read(T0);
        var second = reader.Read(T0.AddSeconds(10));

        var sample = SampleBuilder.Build(first, second, [], 2);

        sample.Host.Cpu.Should().BeNull();
        sample.Processes.Should().OnlyContain(process => process.Cpu == null);
    }

    [Theory]
    [InlineData(@"machine-qemu\x2d4\x2duksf\x2dgames.scope", "uksf-games")]
    [InlineData(@"machine-qemu\x2d3\x2darc.scope", "arc")]
    public void Vm_names_come_from_the_machine_scope(string scope, string expected)
    {
        ProcessReader.VmName(scope).Should().Be(expected);
    }
}
