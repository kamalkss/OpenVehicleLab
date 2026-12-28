namespace OpenVehicleLab.Core.Authorization;

/// <summary>Role the owner assigned to a device identity. Only <see cref="UsbCaptureBridge"/> may be opened for capture.</summary>
public enum DeviceRole
{
    /// <summary>The native USB capture endpoint.</summary>
    UsbCaptureBridge,

    /// <summary>A UART bridge that carries logs only. It is never a capture endpoint.</summary>
    UartLogBridge,

    /// <summary>The outgoing COM port of a paired Bluetooth serial device. Usable only under the Bluetooth scope.</summary>
    BluetoothSerial,

    /// <summary>A commercial USB OBD-II adapter with a USB serial number. Never our own board. Usable only under the USB OBD scopes.</summary>
    UsbObdAdapter,

    /// <summary>A paired Bluetooth LE (GATT) OBD-II adapter. It has no COM port. Usable only under the BLE scopes.</summary>
    BluetoothLeGatt,

    /// <summary>A Windows SAE J2534 Pass-Thru driver (64-bit DLL, SHA-256 bound). Usable only under the J2534 scopes.</summary>
    J2534PassThru,
}
