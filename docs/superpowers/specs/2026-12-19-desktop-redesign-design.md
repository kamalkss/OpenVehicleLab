# Desktop redesign: "daylight rail"

Owner chose direction A on 2026-12-19. Presentation only: no behaviour, storage, protocol or permission change.

## Layout

- One header row (wraps at small widths): open and demo actions, session, manual code entry, link state at the right.
- "Open", "Demo" and "Codes" drop-downs hold the same buttons as before, with the same names and handlers.
- Session facts as labelled fields under the header.
- Seven screens in a left rail; the four Monitor modes as one segmented control.

## Style

- One resource dictionary (`Workbench.xaml`) owns colours and control templates.
- Light surfaces, teal accent; amber for caution and incomplete data, red for faults and a connected car.
- System fonts only. No new packages.

## Must not change

- Truthfulness wording (offline, simulated, pretend car, parked car, listening, incomplete data) stays word for word and at least as prominent.
- Element names and accessibility names stay.
- The app stays read-only toward any car.

## Checks

Build with and without `-p:OvlCar=true`, `tools/verify-all.ps1`, and screenshots of every screen at 1360x860 and 1020x680.
