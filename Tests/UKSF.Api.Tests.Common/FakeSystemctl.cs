using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UKSF.Api.Core.Processes;

namespace UKSF.Api.Tests.Common;

public enum FakeUnitState
{
    Queued,
    Activating,
    Active,
    Inactive,
    Failed,
    QueryError
}

public sealed class FakeSystemctl : IDisposable
{
    private readonly Dictionary<string, FakeUnitState> _units = [];
    private readonly List<string> _stops = [];
    private readonly TempDirectory _specs = new("uksf-unit-specs");

    public FakeSystemctl()
    {
        Units = new LaunchUnits(Run, _specs);
    }

    public LaunchUnits Units { get; }

    public string SpecDirectory => _specs;

    public FakeUnitState? StartTimesOutAs { get; set; }
    public FakeUnitState AfterStart { get; set; } = FakeUnitState.Active;
    public bool MainPidFails { get; set; }
    public int MainPid { get; set; } = 4242;
    public bool StopsTakeEffect { get; set; } = true;
    public bool StopFails { get; set; }
    public bool ListFails { get; set; }
    public Action<string> OnStart { get; set; }

    public IReadOnlyList<string> Stops
    {
        get
        {
            lock (_units) return [.. _stops];
        }
    }

    public IReadOnlyList<string> Started
    {
        get
        {
            lock (_units) return [.. _units.Keys];
        }
    }

    public void Set(string unit, FakeUnitState state)
    {
        lock (_units) _units[unit] = state;
    }

    public FakeUnitState? StateOf(string unit)
    {
        lock (_units) return _units.TryGetValue(unit, out var state) ? state : null;
    }

    public string Run(IReadOnlyList<string> arguments)
    {
        var unit = arguments[^1];
        switch (arguments[0])
        {
            case "start": return Start(unit);
            case "stop":  return Stop(unit);
            case "show" when arguments[1] == "-P":
                return MainPidFails ? throw new InvalidOperationException($"systemctl show {unit} failed") : MainPid.ToString();
            case "show":       return Show(unit);
            case "list-units": return ListUnits(unit);
            default:           throw new InvalidOperationException($"unexpected systemctl {string.Join(' ', arguments)}");
        }
    }

    private string Start(string unit)
    {
        OnStart?.Invoke(unit);
        if (StartTimesOutAs is { } accepted)
        {
            Set(unit, accepted);
            throw new TimeoutException($"systemctl start {unit} did not finish in 30 seconds");
        }

        Set(unit, AfterStart);
        if (AfterStart == FakeUnitState.Active) File.Delete(Path.Combine(_specs, unit["uksf-arma@".Length..^".service".Length]));
        return "";
    }

    private string Stop(string unit)
    {
        lock (_units)
        {
            _stops.Add(unit);
            if (StopFails) throw new InvalidOperationException($"systemctl stop {unit} failed");
            if (StopsTakeEffect && _units.ContainsKey(unit)) _units[unit] = FakeUnitState.Inactive;
        }

        return "";
    }

    private string Show(string unit) =>
        StateOf(unit) switch
        {
            null                     => "LoadState=not-found\nActiveState=inactive\nJob=",
            FakeUnitState.Queued     => "LoadState=loaded\nActiveState=inactive\nJob=812",
            FakeUnitState.Activating => "LoadState=loaded\nActiveState=activating\nJob=812",
            FakeUnitState.Active     => "LoadState=loaded\nActiveState=active\nJob=",
            FakeUnitState.Inactive   => "LoadState=loaded\nActiveState=inactive\nJob=",
            FakeUnitState.Failed     => "LoadState=loaded\nActiveState=failed\nJob=",
            _                        => throw new InvalidOperationException($"Failed to get properties: Connection timed out ({unit})")
        };

    private string ListUnits(string pattern)
    {
        if (ListFails) throw new InvalidOperationException("systemctl list-units failed: Connection timed out");
        var glob = new Regex("^" + Regex.Escape(pattern).Replace("\\*", ".*") + "$");
        lock (_units)
        {
            return string.Join('\n', _units.Where(x => glob.IsMatch(x.Key)).Select(x => $"{x.Key} loaded {Columns(x.Value)} uksf arma"));
        }
    }

    private static string Columns(FakeUnitState state) =>
        state switch
        {
            FakeUnitState.Queued     => "inactive dead start",
            FakeUnitState.Activating => "activating start start",
            FakeUnitState.Inactive   => "inactive dead",
            FakeUnitState.Failed     => "failed failed",
            _                        => "active running"
        };

    public void Dispose() => _specs.Dispose();
}
