# Contributing

Use Windows x64 and the .NET 10 SDK. See the [source layout](docs/source-layout.md) for the responsibility of each project and major module. Follow [the build guide](docs/build.md) and run the relevant regression tests before proposing changes.

- Use a focused branch and explain the behavior changed and how it was tested.
- Add synthetic fixtures for regressions rather than exporting real profiles.
- Keep new download-source and setup conversions conservative, reviewable, and reversible.
- Avoid bundling optional tools or artwork without checking their redistribution terms.
- Do not include tokens, cookies, private profile files, installed program paths or personal logs.
- Preserve upstream copyright notices and existing license terms.
- Contributions are intended for distribution under the project's GPLv2 license; only submit code or assets you have the right to contribute.

- Use appropriate pull-request labels (such as enhancement, bug, accessibility or documentation) for generated release notes.
- Update the canonical guides under `docs/` when changing features. The [wiki landing page](docs/wiki-home.md) is ready to use as a GitHub Wiki Home page and links to those guides, avoiding duplicate documentation.

For compatibility issues, specify the legacy and rewrite versions, expected behavior, and a sanitized reproduction.
