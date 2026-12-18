# ADR-0061 - In-game feedback reports

Accepted: owner request, 2026-12-15. Layer 1 client option, off by default.

## Context

Testers paste screenshots into chat, and the build, place and settings behind
each one get lost. An agent fixing the issue then has to reproduce it blind.

## Decision

A profile field, `FeedbackReports`, defaults to off. It appears in Options as
GUO > World > "Feedback reports (Ctrl+PrintScreen)". When it is off,
PrintScreen and Ctrl+PrintScreen behave exactly as upstream and save a
screenshot. When it is on, Ctrl+PrintScreen or the `-report` command freezes
the current frame and the game state. It then opens a small gump, built from
stock UO gump art, with a notes box and a choice of bug, art or idea. Plain
PrintScreen stays upstream's screenshot.

Saving writes one folder holding `shot.png` and `report.json`. It uses the
fleet's shared feedback format, `org.feedback.v1`, so the client's reports
land in the same inbox as desktop captures (owner, 2026-12-15). The format is
described in [data_formats section 61](../data_formats.md#61-feedback-reports-orgfeedbackv1).
`GUO_FEEDBACK_DIR` chooses the inbox folder. The client builds the folder
under a `.partial` name and renames it when complete. Nothing goes over the
network. The client starts no processes and calls no services, so it does not
mail anyone. Whoever reads the inbox finds the report on disk. The build stamps its git revision into the assembly
(`tools/msbuild/GitRevision.targets`) so each report names its exact build.

`tools/feedback_reports` lists reports. Its `triage` command turns each new
report into a visual-review page through a review tool the user configures.

## Deferred

A shard packet that delivers reports to agents immediately needs a GUO
extended-packet id, a server handler and a size cap for the image. That needs
its own decision. Until then, agents read the report folder directly.

## Consequences

- With the option off, the PrintScreen path is upstream's. One seam carries a
  `PORT DEVIATION (GUO)` marker in `Input/GodotInput.cs`.
- The `-report` command is registered in every build and only prints how to
  enable reports until the option is on.
- Reports include the player's own character name and nearby object names.
  They stay on the player's machine unless the player shares them.

Proof: `--feedback-report-probe` (scenario `tools/scenarios/client/feedback_report.scenario.json`).
