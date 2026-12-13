using System;
using System.IO;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public sealed class SymbolicLinkFactAttribute : FactAttribute
{
    public SymbolicLinkFactAttribute()
    {
        var folder = Path.Combine(Path.GetTempPath(), "symlink-probe-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(folder);
            var target = Path.Combine(folder, "target");
            File.WriteAllText(target, "probe");
            File.CreateSymbolicLink(Path.Combine(folder, "link"), target);
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or IOException or PlatformNotSupportedException)
        {
            Skip = "Cannot create a symbolic link: " + exception.Message;
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
    }
}
