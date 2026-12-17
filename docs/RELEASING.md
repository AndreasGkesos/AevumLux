# Releasing AevumLux

A release is a snapshot you choose to publish. Commits to `master` do not need one.

**Release when users would notice:** a new feature, a fix people would hit, or a security fix. Docs, tests and refactors wait on `master` for the next release. Batching several changes into one release is normal. The version number only matters for releases, so `master` can be ahead of the last one.

Versions are `MAJOR.MINOR.PATCH`: a patch for fixes, a minor for features, a major when something breaks for users.

## Steps

1. **Version.** Set `<Version>` in `AevumLux/AevumLux.csproj`. The installer takes its version from there. Commit it on its own (`chore: bump the version to X.Y.Z`).
2. **Tests.** Run `dotnet test` from the repo root, without `-p:OutDir` (the integration tests start the test server from its own `bin`). All green.
3. **Docs that name numbers.** In the README check the test count, the scenario count, the .NET and Windows App SDK versions, and the "Planned" list.
4. **Third-party notices.** If packages changed, regenerate `THIRD-PARTY-NOTICES.md` from the restored packages (name, version, license). Leave out build-only packages (`Microsoft.Windows.SDK.BuildTools*`).
5. **Installer.** From the repo root run `.\build-installer.bat` (it publishes the app and the test server, then builds the MSI). The MSI is `AevumLux.Installer\bin\Release\AevumLux.Installer.msi`; copy it to `AevumLux-X.Y.Z.msi`. Close the running app first, it locks `bin\`.
6. **Upgrade test.** On one machine: uninstall, install the previous MSI, install the new one over it. Each version installs to `Program Files\AevumLux\<version>\`. Count the files in the new folder against `AevumLux.Installer\staging\App`: they must be identical, and the old folder must be gone. Start the app, start the test server from Settings, run one flow.
7. **Hygiene.** Nothing tracked may hold a secret, a personal path or build output (`git grep` for keys and for your user folder). `docs/reviews/` and `.claude/` must not be tracked or in history.
8. **Push.** `git push origin master`. The tag must point at a commit that is on GitHub.
9. **Release.** Write the notes (what it is, new in this version, install and the SmartScreen warning because the MSI is unsigned, known limits). Then:

   ```
   gh release create vX.Y.Z AevumLux.Installer\bin\Release\AevumLux-X.Y.Z.msi --target master --title "AevumLux X.Y.Z" --notes-file notes.md
   ```

10. **Check.** `gh release view vX.Y.Z`: not a draft, the tag is on the pushed commit, the MSI is listed as uploaded.

The MSI is unsigned, so Windows SmartScreen may warn ("More info", then "Run anyway"). Say so in every release's notes.
