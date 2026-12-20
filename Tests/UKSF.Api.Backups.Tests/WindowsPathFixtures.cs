using System;
using Xunit;

namespace UKSF.Api.Backups.Tests;

public static class BackupPathFixture
{
    public static string PathOf(params string[] segments)
    {
        return OperatingSystem.IsWindows() ? @"C:\" + string.Join('\\', segments) : "/" + string.Join('/', segments);
    }

    public static string EntryOf(params string[] segments)
    {
        return OperatingSystem.IsWindows() ? "files/C/" + string.Join('/', segments) : "files/" + string.Join('/', segments);
    }
}

public sealed class WindowsFactAttribute : FactAttribute
{
    public WindowsFactAttribute()
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip = "Uses Windows drive-letter path fixtures";
        }
    }
}

public sealed class LinuxFactAttribute : FactAttribute
{
    public LinuxFactAttribute()
    {
        if (!OperatingSystem.IsLinux())
        {
            Skip = "Uses Linux path fixtures";
        }
    }
}

public sealed class WindowsTheoryAttribute : TheoryAttribute
{
    public WindowsTheoryAttribute()
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip = "Uses Windows drive-letter path fixtures";
        }
    }
}
