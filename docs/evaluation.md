# Evaluation of the Planner and the Coder

Model `qwen2.5-coder:3b`, 2026-12-28, 8 of 8 tasks.

| Measure | Result |
|---|---|
| Planner returned a usable plan | 8/8 |
| Planner listed the right file | 6/8 |
| Coder produced a valid diff | 6/8 |
| Diff contains the expected text | 6/8 |

The Coder is given the right file even when the Planner missed it, so the two are measured separately. "Contains the expected text" does not mean the code is correct: nothing is built or run.

| Task | Right file | Other files | Diff | Expected text | Plan (s) | Code (s) | Problem |
|---|---|---|---|---|---|---|---|
| Add a Description property to the Project class | no | 5 | yes | yes | 294 | 73 |  |
| Add an Email property to the User class | yes | 0 | no | no | 199 | 511 | the model did not give a usable answer |
| Add a Cancelled value to the ApprovalDecision enum | yes | 5 | yes | yes | 274 | 30 |  |
| Raise MaxAnswerTokens in OllamaChatClient to 1600 | yes | 2 | no | no | 251 | 117 | The lines to replace are not in the file (it looked for "private const int MaxAnswerTokens = 1200;") |
| Change MaxFiles in CodingHandler from 3 to 5 | yes | 4 | yes | yes | 252 | 67 |  |
| Change MaxChangedLinesPerTask in PatchValidator to 3000 | yes | 1 | yes | yes | 189 | 79 |  |
| Change MaxCodingAttempts in StateMachine to 5 | yes | 2 | yes | yes | 194 | 62 |  |
| Add a version field with the value 1.0 to the /health response | no | 4 | yes | yes | 167 | 60 |  |
