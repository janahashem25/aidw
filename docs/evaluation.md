# Evaluation of the Planner and the Coder

Model `qwen2.5-coder:3b`, 2026-12-30, 8 of 8 tasks.

| Measure | Result |
|---|---|
| Planner returned a usable plan | 8/8 |
| Model listed the right file | 7/8 |
| Right file after the plan was narrowed | 8/8 |
| Other files listed by the model, all tasks | 25 |
| Other files after narrowing, all tasks | 5 |
| Coder produced a valid diff | 6/8 |
| Diff contains the expected text | 6/8 |

The Coder is given the right file even when the Planner missed it, so the two are measured separately. "Contains the expected text" does not mean the code is correct: nothing is built or run.

Narrowing keeps only the files that declare a type named in the request, and new files. Both numbers come from the same model answers. The rule was written after reading earlier results of these tasks, and most of them name a type, so they favour it.

| Task | Right file | Other files | Narrowed: right file | Narrowed: other files | Diff | Expected text | Plan (s) | Code (s) | Problem |
|---|---|---|---|---|---|---|---|---|---|
| Add a Description property to the Project class | no | 6 | yes | 1 | yes | yes | 233 | 33 |  |
| Add an Email property to the User class | yes | 4 | yes | 0 | no | no | 144 | 230 | the model did not give a usable answer |
| Add a Cancelled value to the ApprovalDecision enum | yes | 3 | yes | 0 | yes | yes | 106 | 13 |  |
| Raise MaxAnswerTokens in OllamaChatClient to 1600 | yes | 2 | yes | 0 | no | no | 160 | 79 | The lines to replace are not in the file (it looked for "private const int MaxAnswerTokens = 1200;") |
| Change MaxFiles in CodingHandler from 3 to 5 | yes | 1 | yes | 0 | yes | yes | 174 | 33 |  |
| Change MaxChangedLinesPerTask in PatchValidator to 3000 | yes | 1 | yes | 0 | yes | yes | 102 | 35 |  |
| Change MaxCodingAttempts in StateMachine to 5 | yes | 4 | yes | 0 | yes | yes | 138 | 37 |  |
| Add a version field with the value 1.0 to the /health response | yes | 4 | yes | 4 | yes | yes | 179 | 40 |  |
