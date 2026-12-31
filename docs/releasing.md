# Releasing

[← Back to the README](../README.md)

Build commands and release assets are described in [Development](development.md#building-from-source).
New changes go to the `beta` branch first and are published as a prerelease; `main` is updated only after testing.

## Release checklist

- [ ] Version bumped in `Directory.Build.props`, with a changelog entry in `CHANGELOG.md` and `changelogs/`.
- [ ] **Walkthrough up to date:** review the first-run walkthrough steps in
      `src/TarkovOverlay.Core/Help/WalkthroughSteps.cs` (the single place the steps are defined). Update them for any
      new or changed feature, label, setting or default hotkey, and add a step for an important new feature.
      Keep each step's `UiLabels` and `Hotkeys` lists in sync with its text. `WalkthroughReferenceTests` fails when a
      listed label or default hotkey no longer exists, but it can't notice a new feature that has no step yet, so
      this review is still required for every app update.
- [ ] Tests pass (`dotnet test`), apart from known environment-only failures.
- [ ] Release build produced, zips and `SHA256SUMS.txt` checked against the build.
- [ ] README, `docs/user-reference.md` and `CONTROLS.txt` match the current controls and features.
