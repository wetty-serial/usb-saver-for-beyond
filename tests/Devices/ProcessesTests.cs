using System.IO;
using System.Text.RegularExpressions;
using UsbSaverForBeyond.Devices;

namespace UsbSaverForBeyond.Tests;

public sealed class ProcessesTests
{
    [Fact]
    public void Lists_this_process_in_lower_case_with_its_id()
    {
        var running = Processes.Running();
        var name = Path.GetFileName(Environment.ProcessPath!).ToLowerInvariant();
        Assert.Contains(name, running.Keys);
        Assert.Contains(Environment.ProcessId, running.Values);
        Assert.All(running.Keys, key => Assert.Equal(key.ToLowerInvariant(), key));
        Assert.All(running.Values, id => Assert.True(id >= 0));
    }

    [Fact]
    public void Usb_cameras_list_is_sorted_and_unique()
    {
        var cameras = UsbCameras.List();
        Assert.Equal(cameras.OrderBy(camera => camera.Name, StringComparer.Ordinal), cameras);
        Assert.Equal(cameras.Count, cameras.Select(camera => camera.UsbId).Distinct().Count());
        Assert.All(cameras, camera =>
        {
            Assert.Matches(new Regex(@"\A[0-9A-F]{4}:[0-9A-F]{4}\z"), camera.UsbId);
            Assert.NotEmpty(camera.Name);
        });
    }
}
