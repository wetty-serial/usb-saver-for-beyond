using System.Diagnostics;

namespace UsbSaverForBeyond;

/// <summary>Monotonic seconds for the few callers that read a clock: the worker loop and the client.</summary>
internal static class Monotonic
{
    public static double Now => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
}
