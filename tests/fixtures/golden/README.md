# Golden files: the new app's expected results

Each folder holds the expected answers of one part of the new app (contracts, stored documents, NAS commands, label
payloads, PDF layout), read by the unit and integration tests through `tests/Shared/Fixtures.cs`.

They were first recorded from the legacy code (`tools/legacy`, PLAN.md §10 Phase 0 and the feature slices), so the
new app started with the legacy behavior. Since 2026-12-14 (PLAN.md §11) the tests **no longer compare with the legacy
app**: these files belong to the new app. When a behavior changes on purpose, edit the expected values in the same
change, and say why in the folder's README when the change is not obvious.

`tools/legacy` can still record what the legacy code does, for reference: it writes to `TestResults/legacy-recordings/`
and never replaces these files.

Inputs that come from the legacy app and stay so (the new app must keep reading them) are in `../legacy`: the
anonymized production backup and the data-shape inventory.

Tests renamed when the comparison stopped (old name → new name): `tests/RENAMED-TESTS.md`.
