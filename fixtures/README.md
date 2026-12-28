# Synthetic Fixtures

Policy (see [docs/PUBLICATION.md](../docs/PUBLICATION.md) and [docs/contracts/CANONICAL.md](../docs/contracts/CANONICAL.md)):
- Commit **only** deliberately created synthetic scenario definitions (e.g., `fixtures/synthetic/*.json`) and small text-based expected outputs / independent golden vectors.
- Generate SQLite databases and CSV recordings dynamically during tests in temporary workspaces outside Git; do **not** commit binary database fixtures by default.
- Every synthetic fixture must declare explicit `Synthetic` origin, generator version or documented construction, and an independently specified oracle/expected output.
- Never commit real vehicle captures, VINs, registration plates, trip/location data, or proprietary OEM definitions. Add fixtures only with the authorized task that consumes them.
