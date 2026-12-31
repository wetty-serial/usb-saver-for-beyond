using System.Runtime.CompilerServices;

[assembly: Xunit.CollectionBehavior(DisableTestParallelization = true)] // the language is one value for the whole app

namespace UsbSaverForBeyond.Tests;

internal static class TestWords
{
    /// <summary>The tests read the Japanese screen on every PC.</summary>
    [ModuleInitializer]
    internal static void Set() => Words.Japanese = true;
}
