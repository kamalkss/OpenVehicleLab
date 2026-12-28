# Car reader firmware (ESP32-S3 + CAN Pal)

**Not cleared for a car.** Gates G1 to G3 are unpassed. Building this grants no permission to flash, transmit or connect.
See [the real-vehicle plan](../../docs/agents/REAL_VEHICLE_PLAN.md) and [SAFETY.md](../../docs/SAFETY.md).

## What it does

It answers a small, fixed set of text commands over USB and reads standard live data and fault codes from the car.
The list of allowed requests is compiled in from [car-read-table.v3.txt](../../vehicle-profiles/car-read-table.v3.txt).
The PC can never supply a CAN address or frame bytes.

| Build | Can transmit? |
|---|---|
| Default | No. The image contains no transmit call |
| With `sdkconfig.active` | Approved requests and "continue" frames only. Needs decisions D-1 and D-3 |

```
idf.py -D SDKCONFIG_DEFAULTS="sdkconfig.defaults;sdkconfig.active" build
```

Delete any old `sdkconfig` first, or the previous choice stays in force.

## Broadcasts (CAR-27)

`OVLB 1` makes the reader also print every frame it receives, until `OVLB 0`, a reset or a fault. It is off at start and
works in both builds. It sends nothing on the car's network. Each line is whole and never inside a reply line:

| Line | Meaning |
|---|---|
| `B <ms> <S or E> <id> <length> <data>` | One frame with an 11-bit (`S`) or 29-bit (`E`) identifier. No data field at length 0 |
| `B <ms> LOST <n>` | Running total of frames received but not passed on |
| `B <ms> GAP` | The CAN controller restarted. An unknown number of frames was missed |
| `B <ms> END <n>` | Passing on stopped after `n` frame lines |

- `<ms>` is this board's own clock, read when the frame left the receive queue. On a busy bus it can be a little later than the real arrival.
- Reply frames are printed too, so an answer and a broadcast can be compared on one clock. The question itself has no such time.
- Remote frames have no data. They are counted as lost, not printed.
- A lost frame on the board still silences the reader until reset (ADR 0004, point 7). So does a PC that stops reading.
  The USB buffer holds about 0.2 s of a completely full 500 kbit/s bus. This comes from calculation, not measurement.

## Pins (proposal, not yet reviewed)

| Pin | Use |
|---|---|
| GPIO4 | CAN Pal RX |
| GPIO5 | CAN Pal TX, with an external pull-up to 3V3 |
| GPIO6 | Heartbeat to the cut-off circuit |
| GPIO7 | ARM switch, second pole, closes to GND. Open or broken wire means disarmed |

The other ARM pole sits between the cut-off circuit and SLNT, so switching off silences the unit even if the firmware is wrong.

## Requirements for the cut-off circuit

- Release the transceiver within 20 ms of the heartbeat starting.
- Keep it released through pauses of up to 60 ms, when a USB write or a busy bus delays the main loop.
- Return it to silent soon after the heartbeat stops, at either level. The reviewer sets the limit; 150 ms is proposed.

These timings come from reading the code. They have not been measured.
