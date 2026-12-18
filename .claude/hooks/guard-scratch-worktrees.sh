#!/usr/bin/env bash
# Makes a session remove the scratch worktrees that it makes, such as the baseline of an A/B test
# (docs/skills/PROJECT.md, Worktrees).
#
# PreToolUse on shell commands: refuses a git worktree add whose folder is not in .claude/worktrees, and records the
# name of the folder for the session in agent-scratch/<session id>, in the git folder that every worktree shares.
# Stop, with the argument stop: blocks the end of the turn one time while a worktree that the session recorded is still
# in git worktree list, and forgets the ones that are gone. Pure text checks, until a command holds worktree add.
input=$(cat)
field() {
    printf '%s' "$input" | sed -n -E 's/.*"'"$1"'"[[:space:]]*:[[:space:]]*"(([^"\\]|\\.)*)".*/\1/p'
}
# The git folder that every worktree shares, from the session's folder.
common_dir() {
    local dir
    dir=$(field cwd)
    dir=${dir//\\\\//}
    git -C "${dir:-.}" rev-parse --path-format=absolute --git-common-dir 2>/dev/null
}
session=$(field session_id)
[ -n "$session" ] || exit 0

if [ "$1" = stop ]; then
    [[ $input =~ \"stop_hook_active\"[[:space:]]*:[[:space:]]*true ]] && exit 0
    common=$(common_dir) || exit 0
    record="$common/agent-scratch/$session"
    [ -f "$record" ] || exit 0
    mapfile -t paths < <(git -C "$common" worktree list --porcelain | sed -n 's/^worktree //p')
    kept='' left=''
    while IFS= read -r name; do
        for path in "${paths[@]}"; do
            [[ ${path,,} = */.claude/worktrees/"$name" ]] || continue
            kept+="$name"$'\n'
            left+=" git worktree remove --force $path;"
            break
        done
    done < "$record"
    if [ -z "$kept" ]; then
        rm -f "$record"
        exit 0
    fi
    printf '%s' "$kept" > "$record"
    reason="This session made scratch worktrees that are still there. Remove each one before the turn ends (docs/skills/PROJECT.md, Worktrees):$left If one has work that you must keep, tell the user instead."
    printf '{"decision":"block","reason":"%s"}' "${reason//\"/\\\"}"
    exit 0
fi

command=$(field command)
command=${command//\\\\//}
command=${command//\\\"/\"}
command=${command,,}
# Only the arguments of git worktree add, up to the end of that command.
[[ $command =~ worktree[[:space:]]+add([^a-z0-9_-].*|$) ]] || exit 0
command=${BASH_REMATCH[1]%%[;&|]*}
if ! [[ $command =~ \.claude/worktrees/([^/[:space:]\"\']+) ]]; then
    reason="Make a scratch worktree only in the .claude/worktrees folder of the main checkout, as git worktree add --detach <main checkout>/.claude/worktrees/<name> <commit>, and remove it with git worktree remove --force in the same turn (docs/skills/PROJECT.md, Worktrees)."
    printf '{"hookSpecificOutput":{"hookEventName":"PreToolUse","permissionDecision":"deny","permissionDecisionReason":"%s"}}' "${reason//\"/\\\"}"
    exit 0
fi
name=${BASH_REMATCH[1]}
common=$(common_dir) || exit 0
mkdir -p "$common/agent-scratch"
grep -qxF "$name" "$common/agent-scratch/$session" 2>/dev/null || printf '%s\n' "$name" >> "$common/agent-scratch/$session"
exit 0
