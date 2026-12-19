---
name: review-own-diff
description: Review your own finished change as a sceptical stranger, fix what you find and hand it over honestly. Use before every commit you hand over and before saying that work is done. Also use to judge review comments from a person or another agent.
---

# Review your own diff

Assume there is a mistake and look for it. Read `git diff` from the top, not your memory of it.

**1. Scope.** Is every changed line needed for the agreed increment? Take out the rest. Is anything that was agreed missing?

**2. Behaviour.** For each changed path, construct the input or the order of events that breaks it: empty, at the limit, repeated, concurrent, another tenant's, a dependency down halfway, data from before the change. Check the suspicion in the code or by running it. Do not dismiss it because it is unlikely; state it.

**3. What the change made untrue.** Search the whole repository for the old behaviour, name and value: comments, README, ROADMAP, OpenAPI descriptions, Compose files, scripts. Search for other words for the same thing too, e.g. "trim", "by hand", "keeps".

**4. Simplicity.** What can be deleted? Is there already a helper for it? Would a reader who has not seen this conversation understand it?

**5. Claims.** For every sentence you are about to write: did you see it, or assume it? Run the check or mark it as not verified.

Fix what you find within the increment, then go through the changed parts again. Report problems outside it.

## Review comments

Check each one against the code before agreeing or disagreeing:
- **Right:** fix the cause, look for the same mistake elsewhere, and add the test that would have caught it.
- **Right, but a known trade-off or outside the increment:** say so, and propose where it goes.
- **Wrong:** show the code or the run that says so.

Do not agree out of politeness. If you told the human something that turns out to be false, say it plainly.

## Hand over

Short, the result first:
- what changed for the user of the code;
- how it was checked, with results, and **what was not verified**;
- assumptions, remaining weak points and problems noticed on the way;
- the suggested next increment. Then stop.
