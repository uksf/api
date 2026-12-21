using System;
using Xunit;

namespace UKSF.Api.Tests.Common;

public sealed class LinuxFactAttribute : FactAttribute
{
    public LinuxFactAttribute(string reason = "Linux-only")
    {
        if (!OperatingSystem.IsLinux())
        {
            Skip = reason;
        }
    }
}
