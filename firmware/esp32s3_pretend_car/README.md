# Pretend car firmware (desk bench only)

**Never connect this board to a vehicle.** It transmits by itself and pretends to be the car's modules.

It answers like an invented two-module car. All values are made up.
It sends without needing an acknowledgement (`TWAI_MODE_NO_ACK`), because the reader never acknowledges while it only listens.

## Choosing a fault
Press the BOOT button (GPIO0 on most boards; check yours, or change `CONFIG_OVL_PRETEND_BUTTON_GPIO`).
Do not hold it while the board resets, because that starts the chip's download mode.

| Hold | Moves to the next | Choices |
|---|---|---|
| Under 1 s | Fault | none, silent, gearbox-silent, wait-then-answer, wait-forever, refuse, bad-sequence, late |
| 1 to 3 s | Number of stored codes | 1, 2, 3, 20, 0 |
| 3 s or more | Traffic | normal (100 frames/s), busy (about 2,000 frames/s), quiet (replies only) |

It always starts with no fault, 1 code and normal traffic. Each change is printed on the log port.
Normal and busy traffic also repeat the choice in frame `0x5A7` (`0x12FFFF37` with 29-bit addressing) every 500 ms:
byte 0 fault, byte 1 number of codes, byte 2 traffic (0 quiet, 1 normal, 2 busy).
The default is 11-bit addressing, like the Lexus profile. `CONFIG_OVL_PRETEND_HONDA=y` selects 29-bit addressing.
CAN Pal RX goes to GPIO4 and TX to GPIO5. The bench bus needs two 120 ohm terminators.
