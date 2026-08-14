# Code Standards

**Updated:** 2026-08-14

## Naming

- **Python files: `snake_case`** (modules must be importable identifiers). This intentionally overrides the repo-wide kebab-case preference — decision recorded here; do not relitigate per file.
- Everything else (`.md`, `.sql`, `.yml`, `.html`): kebab-case, long descriptive names.
- Functions/vars: `snake_case`; classes: `PascalCase`; env vars: `UPPER_SNAKE`.

## Structure & size

- Every code file < 200 LOC — split by concern before it grows past that.
- All config read via `app.config.Settings` only; no `os.environ` reads elsewhere.
- Comments state constraints/intent, not narration of the next line.

## Quality gates

- `ruff check .` clean (rules: E, F, I, UP, B; line length 100).
- `pytest` green before commit; never skip/disable tests to pass.
- Secrets never logged — pass config dumps through `logging_setup.redact()`; tests assert masking.

## Git

- Conventional commits (`feat:`, `fix:`, `refactor:`, `test:`); no AI references.
- Never commit `.env` or real credentials; `.env.example` carries placeholders only.
