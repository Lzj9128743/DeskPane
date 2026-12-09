# DeskPane development workflow

- Before building application code, stop any running `DeskPane.exe` so the output binary is not locked. Confirm a build succeeded by checking that `DeskPane.dll` has a write time newer than the build start.
- Build self-contained Debug x64 locally with:
  `dotnet build .\src\DeskPane\DeskPane.csproj -p:Platform=x64 -p:RuntimeIdentifier=win-x64 -p:SelfContained=true -p:WindowsAppSDKSelfContained=true`
- Run the test suite with:
  `dotnet test .\tests\DeskPane.Tests\DeskPane.Tests.csproj --configuration Release -p:Platform=x64 -p:RuntimeIdentifier=win-x64 -p:WindowsAppSdkBootstrapInitialize=false`
  A test run only counts as green when `Passed == Total`.
- Release publishing specifies `-p:Platform=x64 -p:RuntimeIdentifier=win-x64 -p:SelfContained=true -p:WindowsAppSDKSelfContained=true` so both portable ZIP and Inno Setup installer remain fully offline-capable.
- Preserve unrelated user changes and release artifacts. Ask before deleting material output directories or installer packages unless the user explicitly authorizes their removal.
- When the root cause diagnosed calls for a deeper fix rather than a bolt-on guard, stop and present the trade-off (root cause, shallow fix with its debt, root fix with its cost) and let the user decide.
- Commits and PRs must not include `Co-Authored-By`, `Generated with`, or any AI/tool attribution trailers (enforced by `.githooks/commit-msg`).
