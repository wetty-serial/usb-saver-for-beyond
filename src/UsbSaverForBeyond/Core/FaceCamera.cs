namespace UsbSaverForBeyond;

/// <summary>
/// Switches the selected face camera, and gives it back when another one is selected.
/// VIVE Facial Tracker: through SRanipatch if SteamVR has it, because that needs no administrator
/// rights. Everything else: by disabling the USB device.
/// </summary>
internal sealed class FaceCamera(IVrClient vr, IUsbSwitch usb)
{
    private (string UsbId, bool Sranipatch)? _off; // the camera this app has turned off, and how

    public bool? Sranipatch { get; set; } // null until SteamVR answers
    public bool? SranipatchOn { get; set; }

    public bool UsesUsb(string usbId) =>
        usbId != "" && (usbId != UsbIds.ViveFacialTracker || Sranipatch is false);

    public void Apply(string usbId, bool on)
    {
        var known = usbId != UsbIds.ViveFacialTracker || Sranipatch is not null;
        if (!known && !on && _off is { } off && off.UsbId == usbId)
            return; // SteamVR has just ended: leave it as it is
        (string UsbId, bool Sranipatch)? target =
            on || usbId == "" || !known ? null : (usbId, !UsesUsb(usbId));
        if (_off is { } previous && previous != target)
        {
            Switch(previous.UsbId, previous.Sranipatch, true);
            _off = null;
        }
        if (target is { } next && _off is null)
        {
            Switch(next.UsbId, next.Sranipatch, false);
            _off = target;
        }
        if (on && UsesUsb(usbId) && usb.State(usbId) == CameraState.Error)
            usb.Request(usbId, true); // until it is back
    }

    private void Switch(string usbId, bool sranipatch, bool on)
    {
        if (sranipatch) vr.SetFace(on);
        else usb.Request(usbId, on);
    }

    /// <summary>The child restored the camera when it ended: apply the decision again.</summary>
    public void VrRestarted()
    {
        if (_off is { } off && off.Sranipatch) _off = null;
    }

    public CameraState State(string usbId, bool connected)
    {
        if (UsesUsb(usbId))
        {
            var state = usb.State(usbId);
            return state == CameraState.On && !connected ? CameraState.Missing : state;
        }
        if (!connected) return CameraState.Missing;
        if (SranipatchOn is null) return _off is not null ? CameraState.Error : CameraState.On;
        return SranipatchOn.Value ? CameraState.On : CameraState.Off;
    }
}
