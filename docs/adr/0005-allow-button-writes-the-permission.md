# ADR 0005 — The Allow button writes the local permission

- Status: **Accepted** by the repository owner on 2026-12-23, with the plan "connect, read and report without PowerShell"
- Date: 2026-12-23
- Task: Allow button (part 2 of 4 of that plan)
- Owner decision: ACCEPTED for the car build only

> **This gives no permission by itself.** It does not approve the first test on a real car (D-13), and all physical gates (`G1` to `G5`) stay unpassed.

## Context

Every physical open needs an entry in a local file outside Git (`open-authorization.v1.json`). Until now no build wrote this file, so the owner had to run a PowerShell script for each visit. A long script that people copy without reading protects less than a short, clear question on the screen.

## Alternatives

- **Keep the script.** No new code, but hard to use, and easy to get wrong.
- **Allow by itself after a check.** Simplest to use, but then nobody decides. Rejected.
- **Longer or permanent permissions.** Fewer clicks, but an old permission could be used on another day. Rejected.

## Decision

1. Only a click on **Allow**, in the car build of the desktop app, writes a permission. The command-line tool, the MCP server and the ordinary app have no code for it. `PermissionWriterGuardTests` checks this.
2. Before the click, the person must tick "This is my adapter" (or board) and "Parked, handbrake on, nobody will drive". Enter does not press the button.
3. One permission names one device and one build, and lasts 4 hours. For a commercial adapter it covers checking it and reading the car. For our own board it covers one purpose only: the pretend car, reading, or listening.
4. It is never renewed automatically. The person can remove it at any time while nothing is connected.
5. The writer makes a new file beside the old one, has the ordinary strict reader accept it, and only then replaces the old one. Valid entries for other devices stay, and expired ones are dropped. A damaged file is copied before it is replaced, and the person is told.
6. `OpenPolicy`, `OpenAuthorizer` and every check before, during and after opening are unchanged. What the button wrote is checked like a file written by hand.

## Consequences

- No PowerShell is needed for a permission. A new build still needs a new one.
- The permission names the device, not the car. The panel shows the chosen car, and choosing another car clears the ticks, but a permission that is still valid stays valid for the same adapter.
- Any program that runs as the same Windows user could always write this file. That has not changed: the file protects against mistakes, not against hostile software on the PC.
- Removing a permission does not close a connection that is already open, so the panel is locked while one is open.
- Damaged copies and an empty lock file can stay beside the permission file.

## Validation

Tests with temporary files, invented devices and the pretend car: no click means no file; wrong device, other build, expired, damaged, inside Git, interrupted write, file in use, two windows at once. The real opening code opens the pretend car after Allow and refuses after Remove. **Not tested:** a real adapter or a real car.

## Reconsideration trigger

A permission that appears without a click, a need for more than one device per visit, or use by more than one person on the same PC.
