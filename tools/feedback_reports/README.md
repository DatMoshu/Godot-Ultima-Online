# feedback_reports

Reads the report folders that the client's feedback gump writes (ADR-0061,
[data_formats section 61](../../docs/data_formats.md#61-feedback-reports-orgfeedbackv1)).
It can also turn each new report into a visual-review page that a lead triages.

```
launchers\dev\feedback_reports.bat list --dir <reports folder> [--new]
launchers\dev\feedback_reports.bat triage --dir <reports folder> --review-tool <visual review run.py> [--out-root <dir>]
```

- `--dir` defaults to `GUO_FEEDBACK_DIR`. The client writes there too when the variable is set.
- `triage` needs a review tool that accepts `new <project> <image> --title T [--out DIR]`, prints the folder it made,
  and accepts `build <dir>`. Pass it with `--review-tool` or `GUO_VISUAL_REVIEW_TOOL`. `list` does not need it.
- The player's note becomes the review's one finding. Its group is the category, and its detail gives the position,
  view, lighting and nearby objects. The review's `build` field names the commit. Each triaged report is marked
  `"status": "seen"`, with a `review_dir` and a history entry, so a later run skips it.
- Reports use the fleet's shared format, `org.feedback.v1`. Any reader of that format can read them, as can this tool.

Tests: `python -m pytest tools/feedback_reports`.
