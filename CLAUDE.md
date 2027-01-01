# Conduit: rules for every change

- `README.md` (English) and `README.nl.md` (Dutch) show visitors what Conduit can do. A change that adds, changes or removes something a user notices updates the text in **both** files in the same pull request, so the page is right when the release is out.
- The pictures make themselves: after every production release `.github/workflows/screenshots.yml` runs `tests/Conduit.App.Tests/ScreenshotTests.cs` and replaces the branch `screenshots`. Never edit that branch or add pictures by hand.
- A new screen or feature that deserves a picture gets a scene in `ScreenshotTests.cs` and a place in both READMEs; `Readme_shows_every_scene` checks that they match.
- Demo data in pictures is always made up (`*.example` names, `192.0.2.x` addresses). Never use real hosts or accounts.
- Technical agreements are in `docs/CONTRACT.md`.
