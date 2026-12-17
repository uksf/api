using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using UKSF.Api.ArmaServer.Telemetry;
using UKSF.Api.ArmaServer.Telemetry.Statistics;

namespace UKSF.Api.ArmaServer.Tests.Telemetry.Statistics;

internal sealed class SegmentWriter
{
    public static readonly DateTime Day = new(2026, 12, 17, 0, 0, 0, DateTimeKind.Utc);
    private const int StartSecond = 72_000;
    private readonly string _run;
    private readonly int _producer;
    private readonly int _segNo;
    private readonly int _rtt;
    private readonly StringBuilder _text = new();

    public SegmentWriter(string run = "run", int producer = 1, int segNo = 1, long offsetMs = 0, int rtt = 0)
    {
        _run = run;
        _producer = producer;
        _segNo = segNo;
        _rtt = rtt;
        var opened = new DateTimeOffset(Day).ToUnixTimeMilliseconds() + StartSecond * 1000L;
        _text.Append($"H\t{run}\t{producer}\t{(producer == 1 ? "server" : "client")}\t{segNo}\t{opened}\t{offsetMs}\t{rtt}\n");
    }

    public SegmentWriter Rebase(long offsetMs)
    {
        var opened = new DateTimeOffset(Day).ToUnixTimeMilliseconds() + StartSecond * 1000L;
        _text.Append($"H\t{_run}\t{_producer}\t{(_producer == 1 ? "server" : "client")}\t{_segNo}\t{opened}\t{offsetMs}\t{_rtt}\n");
        return this;
    }

    public static DateTime TimeOf(int second) => Day.AddSeconds(StartSecond + second);

    public SegmentWriter At(int second, int millisecond = 0)
    {
        _text.Append($"S\t{Day.Year}\t{Day.Month}\t{Day.Day}\t{StartSecond + second}\t{millisecond}\n");
        return this;
    }

    public SegmentWriter Row(int kind, params object[] fields)
    {
        _text.Append("R\t").Append(kind);
        foreach (var field in fields) _text.Append('\t').Append(Token(field));
        _text.Append('\n');
        return this;
    }

    public SegmentWriter Identity(string id, string className, string side, string name = "", string uid = "", int captive = 0) =>
        Row(14, id, className, side, "Alpha 1-1", name, uid, "", captive, 0, "");

    public SegmentWriter Class(string className, string root, string extra) => Row(25, className, root, className, "", extra);

    public SegmentWriter Shot(string shooter, int seq, string weapon, string magazine, string ammo, double[] origin, string controller = "") =>
        Row(1, shooter, seq, weapon, "", "Single", magazine, ammo, origin[0], origin[1], origin[2], 0, 0, 900, controller);

    public SegmentWriter Hit(int seq, string target, double[] position, params string[] selections) =>
        Row(2, seq, target, position[0], position[1], position[2], selections);

    public SegmentWriter Pose(string id, double x, double y, double z) =>
        Row(0, id, x, y, z, 0, 1, 0, 0, 0, 0, "AmovPercMstpSnonWnonDnon", "STAND", 0, 1, 0, 0);

    public SegmentWriter UnarmedPose(string id, double x, double y, double z) =>
        Row(0, id, x, y, z, 0, 1, 0, 0, 0, 0, "AmovPercMstpSnonWnonDnon", "STAND", 0, 0, 0, 0);

    public SegmentWriter VehiclePose(string id, double x, double y, double z) => Row(0, id, x, y, z, 0, 1, 0, 0, 0, 1, 0, 0, 0, 0);

    public byte[] Sealed() => TelemetrySegment.Seal(Encoding.UTF8.GetBytes(_text.ToString()));

    public IEnumerable<TelemetryRow> Rows() => TelemetryRows.Read(Sealed());

    private static string Token(object field) =>
        field switch
        {
            string[] list            => "\u001e" + JsonSerializer.Serialize(list),
            double number            => number.ToString(CultureInfo.InvariantCulture),
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
            _                        => field?.ToString() ?? ""
        };
}
