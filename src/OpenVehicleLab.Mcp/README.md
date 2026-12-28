# Read-only MCP server

Lets Claude Code, Codex or another MCP client look at **finished recordings**.

| Tool | Gives |
|---|---|
| `list_sessions` | The saved recordings |
| `get_checkup` | The whole check-up in plain words |
| `read_faults`, `read_sensors` | Fault codes, and latest, lowest and highest values |
| `read_freeze_frames`, `read_monitors`, `read_findings` | One part of the check-up |
| `read_values_over_time` | The values of one sensor with their times |
| `compare_sessions` | Codes and sensor ranges of two recordings |
| `explain_code` | What a code means, from the car files, with your own note marked as a note |
| `read_derived_signals` | Values calculated from the readings, and why some could not be calculated |
| `compare_to_baseline` | One recording against 3 to 30 earlier recordings of the same car that you name as healthy |
| `read_can_summary` | For each CAN id: how many frames, about how often, and the shortest and longest length |
| `find_can_signal_candidates` | Places in the recorded CAN broadcasts that move like engine speed, road speed, coolant temperature or throttle: id, byte, width, fit and estimated scale. Guesses (`candidate_unverified`), never data bytes |
| `read_bus_topology` | Which modules answered, which stopped answering, and the car's fingerprint without its VIN |
| `read_bookmarks` | Marked moments, with the main sensor readings at most 2 seconds around each |

It cannot reach a car. It holds no serial, adapter or network code, and it has no tool that connects, sends, records, clears or deletes.
It does not read a recording that is still running.

**What you share:** whatever the AI client reads goes to that AI provider. Recordings made by this app hold no VIN or location.
Point it only at a folder whose contents you are happy to share.

## Set up

With the installed car app: press **Ask AI** on the Start page, copy the command and run it in PowerShell. Done.

Without it, build once:

```powershell
dotnet publish src/OpenVehicleLab.Mcp -c Release -o artifacts/mcp
```

The workspace is the folder the app records into, for a car `%USERPROFILE%\OpenVehicleLab-car-workspace`.

Claude Code:

```powershell
claude mcp add openvehiclelab -- "$PWD\artifacts\mcp\ovl-mcp.exe" --workspace "$env:USERPROFILE\OpenVehicleLab-car-workspace"
```

Codex:

```powershell
codex mcp add openvehiclelab -- "$PWD\artifacts\mcp\ovl-mcp.exe" --workspace "$env:USERPROFILE\OpenVehicleLab-car-workspace"
```

Calibration identifiers, their check numbers and module names are left out of the answers. To include them, add
`--include-module-identity` after the workspace path. Whatever the tools return goes to the AI provider you use.

Each recording's `source` comes from what was saved in it, not from its folder name. An answer is at most 64 KiB:
a longer one drops rows from the end and says so with `truncated`, `notShown` and `nextStartAt`. Ask again with
`startAt` set to that number for the next rows.

## What is never returned

- The data bytes of CAN frames. They can hold a VIN, so `read_can_summary` only counts frames.
- Anything from the app's own files under `%LOCALAPPDATA%`, such as your car choice, diary or guided test results.
- In bookmark notes, anything that looks like a VIN, a device address or a file path.

`compare_to_baseline` takes the recordings you name as healthy on your word. It does not read the diary, so it does not know
about repairs. A fault present in every baseline recording will appear normal, and every answer says so. Invented and real
recordings, and recordings of different cars, are never compared.

The car diary is not read. Your own notes in `cars\<car>\my-car.json` are only returned by `explain_code`, for that car.

Then ask, for example: "List my recordings and tell me what the newest one shows."
