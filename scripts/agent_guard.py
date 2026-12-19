"""Stops a coding agent before a command that is hard to undo: a commit on main, a forced push, docker prune.

A PreToolUse hook of Claude Code (.claude/settings.json) and Codex (.codex/hooks.json): reads the event as JSON
from stdin and answers with a JSON decision that both understand. Not with exit code 2: PowerShell turns it into 1,
which blocks nothing.

A guardrail against mistakes, not a security boundary: it does not look into scripts, aliases, variables or
"bash -c", and it lets through what it cannot read. Protecting main is the job of GitHub.
"""

import json
import os
import re
import subprocess
import sys

PROTECTED_BRANCH = "main"

# Text that is not a command: PowerShell here-strings, then the bodies of heredocs (the rest of their first line is).
HERE_STRING = re.compile(r"@(['\"])\n.*?\n\1@", re.DOTALL)
HEREDOC = re.compile(r"(?<!<)<<-?[ \t]*(['\"]?)(\w+)\1([^\n]*)\n(?:.*?\n)?[ \t]*\2(?=\s|$)", re.DOTALL)
QUOTED_OR_COMMENT = re.compile(r"'([^']*)'|\"((?:\\.|[^\"\\])*)\"|(?<!\S)#[^\n]*", re.DOTALL)
SEPARATORS = re.compile(r"[;&|\n()]+")

# Words that may stand before the name of a program.
PREFIX = re.compile(r"\w+=.*|[!{]|if|then|else|elif|do|while|until|sudo|env|command|exec|time|nohup", re.DOTALL)

# Options before the subcommand that take the next word as their value.
GIT_OPTIONS = {"-C", "-c", "--git-dir", "--work-tree", "--namespace"}
DOCKER_OPTIONS = {"-c", "--context", "-H", "--host", "--config", "-l", "--log-level"}


def hide(text: str) -> str:
    """Moves every character out of the way of splitting, so that a quoted text stays one word."""
    return "".join(chr(0xF0000 + ord(char)) if ord(char) < 0x10000 else char for char in text)


def reveal(text: str) -> str:
    return "".join(chr(ord(char) - 0xF0000) if 0xF0000 <= ord(char) < 0x100000 else char for char in text)


def split_commands(text: str) -> list[list[str]]:
    """The simple commands of a shell line, each as its words without quotes."""
    text = text.replace("\r\n", "\n")
    text = HEREDOC.sub(r"\3\n", HERE_STRING.sub("text", text))
    text = re.sub(r"[\\`]\n", " ", text)
    text = QUOTED_OR_COMMENT.sub(lambda match: hide(match[1] or match[2] or ""), text)
    commands = []
    for part in SEPARATORS.split(text):
        words = [reveal(word) for word in part.split()]
        while words and PREFIX.fullmatch(words[0]):
            words.pop(0)
        if words:
            commands.append(words)
    return commands


def subcommand(words: list[str], options_with_value: set[str]) -> tuple[list[str], list[str]]:
    """Splits the words after the program into the global options and the subcommand with its arguments."""
    index = 0
    while index < len(words) and words[index].startswith("-"):
        index += 2 if words[index] in options_with_value else 1
    return words[:index], words[index:]


def in_directory(directory: str, path: str) -> str:
    path = re.sub(r"^/([a-zA-Z])(?=/|$)", r"\1:/", path) if os.name == "nt" else path  # Git Bash: /c/x
    return os.path.join(directory, os.path.expanduser(path))


def git_output(directory: str, *args: str) -> str:
    try:
        return subprocess.run(["git", "-C", directory, *args], capture_output=True, text=True, timeout=5).stdout.strip()
    except (OSError, subprocess.SubprocessError):
        return ""


def switched_to(arguments: list[str], directory: str) -> str | None:
    """The branch that "git switch" or "git checkout" changes to; None when it only restores files."""
    names = [word for word in arguments[1:] if not word.startswith("-")]
    if not names or "--" in arguments:
        return None
    creates = any(word in ("-c", "-C", "--create", "--force-create", "-b", "-B") for word in arguments)
    if arguments[0] == "switch" or creates or git_output(directory, "branch", "--list", names[0]):
        return names[0]
    return None


def is_forced(push_arguments: list[str]) -> bool:
    return any(word == "--force" or word.startswith("+") or re.fullmatch(r"-[a-zA-Z]*f[a-zA-Z]*", word)
               for word in push_arguments)


def reason_to_block(text: str, directory: str) -> str | None:
    branch = None  # the branch an earlier part of the same line has switched to
    for program, *words in split_commands(text):
        name = re.split(r"[\\/]", program)[-1].lower().removesuffix(".exe")
        if name in ("cd", "pushd", "set-location") and words:
            directory, branch = in_directory(directory, words[-1]), None
        elif name == "docker":
            _, arguments = subcommand(words, DOCKER_OPTIONS)
            if "prune" in arguments[:2]:
                return "docker prune also deletes what belongs to other projects. Remove what you started by name."
        elif name == "git":
            options, arguments = subcommand(words, GIT_OPTIONS)
            target = directory
            for option, value in zip(options, options[1:], strict=False):
                target = in_directory(target, value) if option == "-C" else target
            if not arguments:
                continue
            if arguments[0] in ("switch", "checkout"):
                branch = switched_to(arguments, target) or branch
            elif arguments[0] == "push" and is_forced(arguments[1:]):
                return ("a forced push can delete the commits of others. If the human asked you to rewrite pushed "
                        "history, use --force-with-lease.")
            elif arguments[0] == "commit":
                current = branch if branch and target == directory else git_output(target, "branch", "--show-current")
                if current == PROTECTED_BRANCH:
                    return f"never commit to {PROTECTED_BRANCH}. Create a branch first: git switch -c feat/<name>"
    return None


def main() -> None:
    sys.stdin.reconfigure(encoding="utf-8")
    event = json.load(sys.stdin)
    command = (event.get("tool_input") or {}).get("command")
    reason = reason_to_block(command, event.get("cwd") or os.getcwd()) if isinstance(command, str) else None
    if reason:
        print(json.dumps({"hookSpecificOutput": {
            "hookEventName": "PreToolUse",
            "permissionDecision": "deny",
            "permissionDecisionReason": f"Blocked by scripts/agent_guard.py: {reason}",
        }}))


if __name__ == "__main__":
    main()
