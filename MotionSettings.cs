using System;
using System.Runtime.InteropServices;

namespace GraphLab;

internal static class MotionSettings
{
    private const uint GetClientAreaAnimation = 0x1042;

    public static bool Enabled { get; } =
        !OperatingSystem.IsWindows() ||
        !SystemParametersInfo(GetClientAreaAnimation, 0, out int enabled, 0) ||
        enabled != 0;

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(uint action, uint param, out int value, uint flags);
}
