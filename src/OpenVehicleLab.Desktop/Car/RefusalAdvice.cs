using OpenVehicleLab.Core.Authorization;

namespace OpenVehicleLab.Desktop.Car;

internal enum RefusalFix
{
    None,
    AllowAgain,
    SearchAgain,
    OpenBluetoothSettings,
}

/// <summary>What a person can do about a refused open. It never does it for them.</summary>
internal static class RefusalAdvice
{
    /// <param name="isAllowed">Whether the permission file allows the chosen device now.</param>
    public static RefusalFix For(OpenDenialReason reason, bool isBluetooth, bool isAllowed) => reason switch
    {
        OpenDenialReason.PolicyMissing or OpenDenialReason.PolicyUnreadable or OpenDenialReason.PolicyInvalid
            or OpenDenialReason.ScopeNotGranted or OpenDenialReason.BuildMismatch or OpenDenialReason.Expired
            or OpenDenialReason.NotYetValid or OpenDenialReason.DurationExceedsGrant => RefusalFix.AllowAgain,

        // Allowed, and still not the granted device: another one is there now.
        OpenDenialReason.IdentityMismatch => isAllowed ? RefusalFix.SearchAgain : RefusalFix.AllowAgain,
        OpenDenialReason.NotPaired => RefusalFix.OpenBluetoothSettings,
        OpenDenialReason.EndpointListUnavailable => isBluetooth ? RefusalFix.OpenBluetoothSettings : RefusalFix.SearchAgain,
        OpenDenialReason.EndpointNotFound or OpenDenialReason.EndpointAmbiguous or OpenDenialReason.ArrivalChanged
            or OpenDenialReason.ProfileNotReviewed => RefusalFix.SearchAgain,
        _ => RefusalFix.None,
    };

    public static string Text(RefusalFix fix) => fix switch
    {
        RefusalFix.AllowAgain => "Nothing was opened, because there is no permission that covers this now. Tick both boxes and press Allow.",
        RefusalFix.SearchAgain => "The chosen device is not there any more, or it is not the right one. Search again and choose it.",
        RefusalFix.OpenBluetoothSettings => "Switch Bluetooth on and check the adapter in Windows. Then search again.",
        _ => "Nothing was opened. This device cannot be used. The message says why.",
    };
}
