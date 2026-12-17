# Releasing AevumLux

A release is a snapshot you choose to publish. Commits to `master` do not need one.

**Release when users would notice:** a new feature, a fix people would hit, or a security fix. Docs, tests and refactors wait on `master` for the next release. Batching several changes into one release is normal. The version number only matters for releases, so `master` can be ahead of the last one.

Versions are `MAJOR.MINOR.PATCH`: a patch for fixes, a minor for features, a major when something breaks for users.

## Steps

Commands are for PowerShell, run from the repo root. Replace `X.Y.Z` with the new version.

### 1. Version

Edit the line `<Version>X.Y.Z</Version>` in `AevumLux\AevumLux.csproj`. The installer reads it from there.

```powershell
git add AevumLux/AevumLux.csproj
git commit -m "chore: bump the version to X.Y.Z"
```

### 2. Tests

```powershell
dotnet test
```

Do not pass `-p:OutDir`: the integration tests start the test server from its own `bin`, and OutDir leaves it stale. Everything must pass. Note the total for step 3.

### 3. Docs that name numbers

Open `README.md` and check the test count, the scenario count, the .NET and Windows App SDK versions, and the "Planned" list.

```powershell
git grep -n -i -E "tests|scenarios" README.md
```

### 4. Third-party notices

Only if packages changed (`git diff <last tag> -- "*.csproj"`). Regenerate `THIRD-PARTY-NOTICES.md` from `AevumLux\obj\project.assets.json` and `AevumLux.TestIdentityServer\obj\project.assets.json` (after `dotnet restore`): one row per package with name, version and license from its `.nuspec` in `%USERPROFILE%\.nuget\packages`. Leave out the build-only `Microsoft.Windows.SDK.BuildTools*` packages.

### 5. Installer

Close the running app first: it locks `bin\`. Visual Studio with the C++ tools must be installed (the script copies the Visual C++ runtime).

```powershell
cmd /c ".\build-installer.bat"
Copy-Item AevumLux.Installer\bin\Release\AevumLux.Installer.msi AevumLux.Installer\bin\Release\AevumLux-X.Y.Z.msi
```

It takes about a minute. The MSI is in `AevumLux.Installer\bin\Release\` (git-ignored).

### 6. Upgrade test

1. Uninstall AevumLux (Settings, Apps).
2. Install the previous MSI, then the new one over it (double-click).
3. Compare the install folder with what was staged; the two counts must be equal, and the old version's folder must be gone:

```powershell
(Get-ChildItem "C:\Program Files\AevumLux\X.Y.Z" -Recurse -File).Count
(Get-ChildItem AevumLux.Installer\staging\App -Recurse -File).Count
Get-ChildItem "C:\Program Files\AevumLux"
```

4. Start the app, start the test server from Settings, run one flow.

### 7. Hygiene

Nothing tracked may hold a secret, a personal path or build output.

```powershell
git ls-files | Select-String -Pattern "(^|/)(bin|obj|node_modules|staging)/"
git grep -n -I -E "BEGIN (RSA |EC )?PRIVATE KEY|ghp_[A-Za-z0-9]{20,}"
git grep -n -I -i "C:\\Users\\"
git ls-files docs .claude
```

The first three print nothing. The last lists only `docs/images/*` and `docs/RELEASING.md`: `docs/reviews/` and `.claude/` are never tracked.

### 8. Push

```powershell
git push origin master
git status -sb
```

The second line must show no `ahead`. A tag has to point at a commit that is on GitHub.

### 9. Release

Write the notes in a file outside the repo, for example `notes.md`: what it is, what is new, the install steps with the SmartScreen warning (the MSI is unsigned), known limits. Then:

```powershell
gh release create vX.Y.Z AevumLux.Installer\bin\Release\AevumLux-X.Y.Z.msi --target master --title "AevumLux X.Y.Z" --notes-file notes.md
```

This creates the tag and publishes the release. Add `--draft` to look at it on GitHub before it is public, then publish it from the release page.

### 10. Check

```powershell
gh release view vX.Y.Z --json tagName,isDraft,targetCommitish,assets
git ls-remote --tags origin
git rev-parse HEAD
```

It is not a draft, the MSI is listed as `uploaded` with the right size, and the tag's commit equals `HEAD`.

The MSI is unsigned, so Windows SmartScreen may warn ("More info", then "Run anyway"). Say so in every release's notes.
