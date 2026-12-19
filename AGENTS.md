# Instructions for coding agents

AnomalyGuard is a Dapr demo: a .NET 10 API stores transactions, a Python worker scores them, and they talk through Dapr sidecars over Redis Streams. [README.md](README.md) explains the design and its known limitations, [ROADMAP.md](ROADMAP.md) what comes next and what is out of scope. Read the parts that concern your task first.

## How to work

One increment at a time: **agree on it, build it, prove it, criticise it, hand it over, stop.**

| When | Skill |
|---|---|
| Before the first edit, unless the change is one obvious step | `slice-into-increments` |
| Whenever behaviour changes, and for every bug fix | `prove-change-with-tests` |
| Before every commit you hand over, and when you get review comments | `review-own-diff` |

The skills are in `.agents/skills/<name>/SKILL.md`. If your tool does not load them by itself, read the file. `.claude/skills` is a copy for Claude Code: edit `.agents/skills`, then run `rm -rf .claude/skills && cp -r .agents/skills .claude/skills`. CI compares the two.

### Boundaries of an increment

- It does one thing, named by one sentence without "and". It is complete: code, tests and docs together, with every check passing.
- Guideline: up to about 200 changed lines, tests included, in up to 8 files. If it grows past that, stop and split it, or say why it cannot be split.
- Change only what the increment needs. Report other problems you notice; do not fix them on the way.
- No code for later: no unused options, abstractions or parameters.
- Do not start the next increment until the human has seen this one, unless they approved several in advance.

### Ask the human

Look in the code, tests, docs and git history first. Then ask, instead of guessing, when:

- the request has two readings that lead to different behaviour;
- you would change a contract in a way the request does not name: an HTTP status or body, a message in `tests/contracts`, the database schema, a default setting;
- it needs a new dependency, weakens security, or can lose data;
- the code contradicts the request, or you would have to drop something that was asked for.

Ask one short question with the options and your recommendation. Decide the rest yourself, and name the assumption when you hand over.

**Only on request:** pushing, opening or merging a pull request, rewriting pushed history, deleting branches, files that are not yours, or Docker volumes.

A hook (`scripts/agent_guard.py`) blocks commits on `main`, `git push --force` and `docker ... prune`. When it stops you, do not rephrase the command to get past it: follow its advice or ask. In Codex, hooks run only after the human has trusted them with `/hooks`.

## Code

- The API has four layers in `src/AnomalyGuard.Api`: `Presentation` -> `Application` -> `Domain`, with `Infrastructure` implementing the interfaces in `Application/Abstractions`. `Domain` depends on nothing.
- Follow the pattern next to your change before inventing one. Prefer the simplest code that is correct.
- Expected outcomes are result types mapped to a status in the endpoint (see `CreateTransactionResult`), not exceptions.
- Whatever a caller reads or writes is checked against its tenant. An unknown resource and another tenant's get the same 404.
- The API sends messages through the outbox, in the same database transaction as the data. Consumers must cope with duplicates.
- Money is `decimal` in C# and a decimal string in messages, never a float, and is never rounded. Timestamps carry an offset.
- Take the time from `TimeProvider`, so tests control it.
- A message change starts in `tests/contracts` and covers both services.
- Comments say why, not what. Text in the repository is plain English.

## Checks

Run those for the part you changed; CI runs all of them.

```bash
# API: the tests need Docker
dotnet format --verify-no-changes --exclude src/AnomalyGuard.Api/Infrastructure/Persistence/Migrations
dotnet build -c Release -warnaserror
dotnet test --no-build -c Release

# Worker, and all other Python files; in src/anomaly-worker
uv run --locked ruff check ../..
uv run --locked ruff format --check ../..
uv run --locked pytest

# The real stack, for changes to infrastructure/, messaging or the calls between services: needs Docker, takes minutes
python3 tests/e2e/run_e2e.py
```

- Run one Docker-based check at a time. Touch only containers and volumes you started; never prune.
- On Windows, "Application Control" may block a fresh test DLL (`0x800711C7`). Such a run proves nothing. Do not work around the policy: repeat the run, and report it if it stays blocked.
- A check you did not run, or that did not finish, is "not verified". Say so.

## Git

- Branch from an up-to-date `main`: `feat/`, `fix/`, `test/`, `docs/` or `chore/`. Never commit to `main`.
- Fix review comments on the branch they are about, not on a new one.
- One commit per increment. The subject says what changes for the reader, the body why.
