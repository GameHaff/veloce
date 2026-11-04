using System;
using Veloce.Core;
using Xunit;

namespace Veloce.Tests
{
    public class WindowsVersionInfoTests
    {
        // Windows 11 reports major version 10, so the sidebar showed "Windows 10 (Build 26300)" on Windows 11.
        [Theory]
        [InlineData(10, 26300, "Windows 11")]
        [InlineData(10, 22000, "Windows 11")]
        [InlineData(10, 19045, "Windows 10")]
        [InlineData(6, 3, "Windows 6")]
        public void GetDisplayName_DistinguishesWindows11(int major, int build, string expected)
        {
            Assert.Equal(expected, WindowsVersionInfo.GetDisplayName(new Version(major, 0, build)));
        }
    }
}
