# ADR 0006 — Find the CAN protocol of a car whose protocol is unknown

- Status: Accepted
- Date: 2026-12-28
- Task: Bluetooth LE auto-detection, CAN only
- Owner decision: Scope approved in chat on 2026-12-28 ("CAN first"). The owner approved building it on 2026-12-28.

## Context

- The Honda Civic 2008 (UK) is blocked because nobody has checked its protocol (`CarProfile.HondaCivic` has no protocol command).
- Published logger guides report CAN at 500 kbit/s for the 2005-2011 range ([plan 3.1](../agents/REAL_VEHICLE_PLAN.md)). The owner's car is unchecked.
- The last check before the wire (`ApprovedCommandGate`) already allows `ATSP6` and `ATSP7`, and already refuses `ATSP0` on commercial adapters.

## Alternatives

1. **Adapter's own search (`ATSP0`).** Smallest change, but the adapter also tries other speeds. A wrong speed can disturb a car's CAN network. Rejected.
2. **Owner reads the protocol with a handheld code reader, then we fix it in the profile.** No new behaviour, but needs a second tool.
3. **The app tries its two CAN 500 kbit/s settings itself.** Proposed.

## Proposed decision

For a car with no known protocol, on a Bluetooth LE adapter only:

1. After the usual permission, adapter setup and battery checks, select `ATSP6` (11-bit) and ask `0100` once.
2. If there is no complete positive reply, select `ATSP7` (29-bit) and ask `0100` once.
3. The first setting with a valid reply is confirmed with `ATDPN` and used for the normal standard reading, exactly as for a car with a known protocol. That reading starts by asking `0100` again.
4. If neither answers, stop. Say that no CAN answer was received, that the car may use K-line, which this route does not read yet, and that the ignition may be off.

Limits that do not change:

- Never `ATSP0`, `ATSPA`, 250 kbit/s or K-line.
- At most two questions are sent to find the protocol. No retry and no reconnect.
- The result is not saved. It is found again at each connection.
- Cars with a known protocol (IS250, CR-V) behave as before.
- No new request reaches the car: `0100` is already approved. The VIN is never asked. Nothing is cleared or written.
- The reader firmware route, J2534, serial Bluetooth and USB stay blocked for the Civic.

## Consequences

- The Civic can be chosen on the Bluetooth LE route and shown as "protocol will be checked" instead of "blocked".
- On a car that is 29-bit, one 11-bit question goes out first at the correct speed and gets no answer.
- If the car's CAN is not at 500 kbit/s, or pins 6 and 14 carry no CAN, the two questions could cause bus errors or get no answer. Published guides suggest this is unlikely for the Civic, but it is unchecked.
- A successful detection shows what this car answered. It does not confirm module addresses or brand data.
- `car-profiles.v1.txt` stays `blocked` for the Civic: it describes our own reader's read table, which still cannot read it.
- The manual Bluetooth LE screens still refuse the Civic; only the step-by-step connection looks for the protocol.
- K-line needs its own decision: a new reply decoder and slower timing.

## Validation

Pretend adapter only:

- 11-bit answers first; 29-bit answers second; neither answers.
- `NO DATA`, `CAN ERROR`, `UNABLE TO CONNECT`, a partial reply and a lost link.
- The command log never holds `ATSP0` or any request outside the existing list.
- IS250 and CR-V command logs are unchanged.

This does not pass gates G1 to G5 and does not approve connecting to a car (D-13 still applies).

## Reconsideration trigger

The Civic answers neither setting, or a code reader reports K-line or another speed.
