"""Tests of scripts/agent_guard.py, run as the agents run it: JSON on stdin, a JSON decision on stdout.

Standard library only: python3 -m unittest discover tests/agents
"""

import json
import pathlib
import subprocess
import sys
import tempfile
import unittest

GUARD = pathlib.Path(__file__).resolve().parents[2] / "scripts" / "agent_guard.py"

BLOCKED_ANYWHERE = [
    "git push --force",
    "git push -f origin feat/x",
    "git push -uf origin feat/x",
    "git push origin +feat/x",
    "git push origin feat/x '--force'",
    "git push --force-with-lease --force",
    "git -C some/dir push --force",
    "git -c http.proxy=x push --force",
    "GIT_TRACE=1 git push --force",
    '"C:\\Program Files\\Git\\cmd\\git.exe" push --force',
    "git status && git push --force",
    "git status\ngit push --force",
    "git push \\\n  --force",
    "if true; then git push --force; fi",
    "echo $(git push --force)",
    "# don't do this\ngit push --force\necho 'done'",
    "cat <<'E'\nsome text\nE\ngit push --force",
    "docker system prune -af",
    "docker volume prune",
    "docker --context other system prune",
    "docker.exe image prune",
]

ALLOWED_ON_MAIN = [
    "git status",
    "git push origin feat/x",
    "git push --force-with-lease origin feat/x",
    "git push --follow-tags",
    "git push origin feat/force",
    "git log --grep commit",
    "echo git push --force",
    "echo 'git push --force; docker system prune'",
    "# git push --force",
    "cat > notes.md <<'E'\ngit push --force\ndocker system prune\nE",
    "docker run --rm alpine echo prune",
    "docker compose down",
    "git switch -c feat/new && git commit -m x",
    "git checkout -b feat/new main && git commit -m x",
    "git switch feat/existing && git commit -m x",
    "git checkout feat/existing; git commit -m x",
]

BLOCKED_ON_MAIN = [
    "git commit -m x",
    "git add . && git commit -m x",
    "git commit --amend --no-edit",
    "git commit -F - <<'E'\nfeat: x\nE",
    "git checkout README.md && git commit -m x",
    "git checkout -- README.md && git commit -m x",
]

ALLOWED_ON_A_BRANCH = [
    "git commit -m 'feat: x'",
    'git commit -m "don\'t git push --force"',
    "git commit -F - <<'E'\nNever run\ngit push --force\nor docker system prune. It's bad.\nE",
    "git commit -m @'\nDon't run\ngit push --force\n'@",
]


def git(directory: str, *args: str) -> None:
    subprocess.run(["git", "-C", directory, *args], check=True, capture_output=True)


def guard(command: object, cwd: str) -> subprocess.CompletedProcess:
    event = {"hook_event_name": "PreToolUse", "tool_name": "Bash", "cwd": cwd, "tool_input": {"command": command}}
    return subprocess.run([sys.executable, str(GUARD)], input=json.dumps(event), capture_output=True, text=True)


class AgentGuardTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls) -> None:
        directory = tempfile.TemporaryDirectory()
        cls.addClassCleanup(directory.cleanup)
        cls.main, cls.branch = (str(pathlib.Path(directory.name, name)) for name in ("on main", "on-branch"))
        for path, branch in ((cls.main, "main"), (cls.branch, "feat/x")):
            subprocess.run(["git", "init", "-q", "-b", branch, path], check=True, capture_output=True)
            git(path, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "--allow-empty", "-m", "x")
        git(cls.main, "branch", "feat/existing")

    def check(self, commands: list[str], cwd: str, blocked: bool) -> None:
        for command in commands:
            with self.subTest(command=command):
                result = guard(command, cwd)
                self.assertEqual((0, ""), (result.returncode, result.stderr))
                if blocked:
                    self.assertEqual("deny", json.loads(result.stdout)["hookSpecificOutput"]["permissionDecision"])
                else:
                    self.assertEqual("", result.stdout)

    def test_blocks_dangerous_commands_on_any_branch(self) -> None:
        self.check(BLOCKED_ANYWHERE, self.branch, blocked=True)

    def test_allows_harmless_commands(self) -> None:
        self.check(ALLOWED_ON_MAIN, self.main, blocked=False)

    def test_blocks_a_commit_on_main(self) -> None:
        self.check(BLOCKED_ON_MAIN, self.main, blocked=True)

    def test_allows_a_commit_on_a_branch_whatever_its_message_says(self) -> None:
        self.check(ALLOWED_ON_A_BRANCH, self.branch, blocked=False)

    def test_checks_the_branch_where_the_command_runs(self) -> None:
        self.check(
            [
                f"cd '{self.main}' && git commit -m x",
                f"git -C '{self.main}' commit -m x",
                "git switch main && git commit -m x",
            ],
            self.branch,
            blocked=True,
        )
        self.check(
            [f"cd '{self.branch}' && git commit -m x", f"git -C '{self.branch}' commit -m x"], self.main, blocked=False
        )

    def test_ignores_input_without_a_command(self) -> None:
        self.check([None, "", "git commit"], tempfile.gettempdir(), blocked=False)  # the last one: not a repository


if __name__ == "__main__":
    unittest.main()
