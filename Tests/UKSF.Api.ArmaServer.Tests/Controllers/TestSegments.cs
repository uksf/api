using System;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using UKSF.Api.ArmaServer.Telemetry;

namespace UKSF.Api.ArmaServer.Tests.Controllers;

internal static class TestSegments
{
    public static string Lines(string run, int producer, int segNo, string row) => $"H\t{run}\t{producer}\tdedi\t{segNo}\t1710000000000\t0\t0\nS\t{row}\n";

    public static byte[] Sealed(string run, int producer, int segNo, string row) =>
        TelemetrySegment.Seal(Encoding.UTF8.GetBytes(Lines(run, producer, segNo, row)));

    public static byte[] SealedOfAtLeast(string run, int producer, int segNo, int bytes)
    {
        var padding = new byte[bytes];
        new Random(segNo).NextBytes(padding);
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.NoCompression, true))
        {
            gzip.Write(Encoding.UTF8.GetBytes(Lines(run, producer, segNo, "padded")));
            gzip.Write(padding);
        }

        return output.ToArray();
    }

    public static byte[] WithHeaderCrc(byte[] member, bool damaged)
    {
        var header = member[..10];
        header[3] |= 0x02;
        var crc = 0xFFFFFFFFu;
        foreach (var value in header)
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++) crc = (crc & 1) != 0 ? 0xEDB88320 ^ (crc >> 1) : crc >> 1;
        }

        var check = (ushort)(~crc ^ (damaged ? 0xFFFFu : 0u));
        return [.. header, (byte)check, (byte)(check >> 8), .. member[10..]];
    }

    public static TelemetryService Started(this TelemetryService service)
    {
        service.Start([]);
        return service;
    }

    public static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    public static string Unseal(string path)
    {
        using var file = File.OpenRead(path);
        using var gzip = new GZipStream(file, CompressionMode.Decompress);
        using var reader = new StreamReader(gzip, Encoding.UTF8);
        return reader.ReadToEnd();
    }
}
