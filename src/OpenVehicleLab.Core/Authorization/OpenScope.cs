namespace OpenVehicleLab.Core.Authorization;

/// <summary>What a physical open may be used for. Scopes never imply one another.</summary>
public enum OpenScope
{
    /// <summary>Synthetic USB evidence acquisition (firmware-generated data only).</summary>
    SyntheticUsb,

    /// <summary>Gate G1 bench passive CAN listen-only acquisition.</summary>
    G1CanListenOnly,

    /// <summary>Reserved for a future G2 review. No host command requests it yet, so nothing can open under it.</summary>
    G2Reserved,

    /// <summary>Car reader asking the invented car on the desk. Never a vehicle.</summary>
    BenchPretendCar,

    /// <summary>Gate G3: approved read requests to a real, parked car. Only the car build may use it.</summary>
    G3CarRead,

    /// <summary>Gate G2: listen only to a real, parked car with the listener firmware. Only the car build may use it.</summary>
    G2CarListen,

    /// <summary>A Bluetooth ELM327-type adapter, over its Windows COM port. Only the car build may use it.</summary>
    G3BluetoothAdapter,

    /// <summary>Gate G3: approved read requests to a real, parked car through a Bluetooth adapter. Separate from identifying it.</summary>
    G3BluetoothRead,

    /// <summary>Check a commercial USB OBD-II adapter. Asks the car nothing. Only the car build may use it.</summary>
    G3UsbObdAdapter,

    /// <summary>Gate G3: approved read requests to a real, parked car through a USB OBD-II adapter. Separate from checking it.</summary>
    G3UsbObdRead,

    /// <summary>Check a paired Bluetooth LE OBD-II adapter. Asks the car nothing. Only the car build may use it.</summary>
    G3BleAdapter,

    /// <summary>Gate G3: approved read requests to a real, parked car through a Bluetooth LE adapter. Separate from checking it.</summary>
    G3BleRead,

    /// <summary>
    /// Check a J2534 interface only: open it, read its versions and the voltage it measures, close it. It never connects
    /// to the car's network. Only the car build may use it.
    /// </summary>
    G3J2534Adapter,

    /// <summary>Gate G3: approved read requests to a real, parked car through a J2534 interface. Separate from checking it.</summary>
    G3J2534Read,

    /// <summary>
    /// Gate G4: reads of other modules (UDS 0x19 and 0x22, KWP 0x21) named by a reviewed vehicle definition. No G3
    /// permission covers it. Only the car build may use it, and no screen asks for it yet.
    /// </summary>
    G4EnhancedRead,

    /// <summary>
    /// Gate G4 through a Bluetooth LE ELM327-type adapter. Neither a G3 permission nor <see cref="G4EnhancedRead"/> covers
    /// it. Only the car build may use it, and no screen asks for it yet.
    /// </summary>
    G4BleEnhancedRead,

    /// <summary>Gate G4 through a USB OBD-II adapter, under the same limits as <see cref="G4BleEnhancedRead"/>.</summary>
    G4UsbObdEnhancedRead,
}
