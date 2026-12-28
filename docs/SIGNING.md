# Code signing policy

MashiroCast is applying to the SignPath Foundation program. No Foundation certificate has been granted. The Windows builds through 0.31.1 were distributed without a MashiroCast Authenticode signature. The Android APK uses its existing local release key.

Attribution for future releases approved and signed under this program only

Free code signing provided by [SignPath.io](https://signpath.io/), certificate by [SignPath Foundation](https://signpath.org/).

## Responsibilities

- Committer, reviewer and signing approver — [Sheldon2233](https://github.com/Sheldon2233), project maintainer. This is a single-maintainer project.
- External contributions require maintainer review. All team members must use multi-factor authentication on GitHub and SignPath. The maintainer reviews the commit, diff, workflow, tests, artifact contents and version before manually approving each signing request. A submitter credential cannot approve a release.
- A suspected incident stops releases pending investigation and notification to SignPath. Report misuse to [SignPath Foundation](https://signpath.org/terms). Avoid posting logs containing private information.
- See the [privacy policy](https://github.com/Sheldon2233/MashiroCast/blob/main/docs/PRIVACY.md) and [source and downloads](https://github.com/Sheldon2233/MashiroCast#readme).

## Signing boundary

Only `MashiroCast.exe` and `viewer.exe` are eligible. Both are compiled from this repository on GitHub-hosted Windows runners. The signing input is a GitHub Actions artifact containing exactly these two files. Both require the product name MashiroCast and matching four-part product and file versions. No arbitrary uploads or externally supplied artifact IDs are accepted by the workflow.

The portable ZIP also includes a modified scrcpy player and server, ADB, FFmpeg, SDL, native helper libraries, fonts and other dependencies. Their code, licenses and any existing signatures remain separate. Neither the ZIP itself nor these dependencies are submitted for Foundation signing. The Android keystore, password and APK are excluded. A SHA-256 checksum verifies file integrity against the published digest and does not authenticate a publisher.

## Maintainer setup after acceptance

1. Enable MFA. In SignPath link only this repository, require GitHub-hosted builds from `main` and [the Windows workflow](https://github.com/Sheldon2233/MashiroCast/actions/workflows/windows.yml), and require human approval for every release. Import [the artifact configuration](https://github.com/Sheldon2233/MashiroCast/blob/main/docs/signpath.xml). Set the maintainer as approver. Use a submitter-only CI account.
2. Restrict the GitHub environment `signpath` to the protected `main` branch. Add the environment secret `SIGNPATH_API_TOKEN` and environment variables `SIGNPATH_ORGANIZATION_ID`, `SIGNPATH_PROJECT_SLUG`, `SIGNPATH_SIGNING_POLICY_SLUG` and `SIGNPATH_ARTIFACT_CONFIGURATION_SLUG` from the approved project. Never put Android credentials into GitHub or SignPath.
3. Pushes to main and pull requests only compile and test. Run the workflow manually on main with signing unchecked for an unsigned portable build. For a release, update both EXE versions and run on main with signing checked. Confirm both names, version, source and run ID in SignPath. Decline unexpected requests. A failed signing request cannot produce a fallback unsigned release.
4. Download the portable artifact from that run. Verify the checksum, the two signed files and timestamps in Windows, then test with the locally signed APK from the same revision. Publish only after verification. Include a [Code signing policy](https://github.com/Sheldon2233/MashiroCast/blob/main/docs/SIGNING.md) link in the release notes and identify the two covered files. Update the enrollment status on this page at that time.

The workflow has no release write permission. Local builds remain available via `./scripts/build.ps1`. For Windows alone use `./scripts/build.ps1 -WindowsOnly` followed by `./scripts/package.ps1 -WindowsOnly` in a clean checkout. See [SignPath's GitHub integration](https://docs.signpath.io/trusted-build-systems/github) and [program terms](https://signpath.org/terms).
