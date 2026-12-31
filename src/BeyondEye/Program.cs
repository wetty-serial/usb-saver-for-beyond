// The official utility runs the eye camera while this process exists. It does nothing else.
using System.Threading;

internal static class Program
{
    private static void Main() => Thread.Sleep(Timeout.Infinite);
}
