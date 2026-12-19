---
name: slice-into-increments
description: Turn a request into small, separately reviewable increments and agree on the first one before editing. Use before starting a feature, refactoring or a fix that touches more than one place, and when a change grows beyond its increment. Skip for a typo or another single obvious step.
---

# Slice into increments

**1. Find out what is true today.** Read the code, its tests, and the README and ROADMAP parts about it. Try the current behaviour when you can: the request may already be met, or rest on a wrong assumption. Tell the human if so.

**2. Settle what is unclear.** Use "Ask the human" in `AGENTS.md`. Ask before planning around a guess.

**3. Cut by behaviour, not by layer.** Each slice goes through every layer it needs and leaves `main` working and releasable. "Repository first, endpoint later" is not a slice: nobody can check the first half.

Ways to cut, in the order to try them:
- a refactoring that makes the change easy, with no change in behaviour, then the change;
- the main case, then each further rule or error case;
- one service first, if the other keeps working with both the old and the new message;
- for a schema or message change: add the new form, move users to it, remove the old one.

Put the slice that could prove the plan wrong first.

**4. Write down the first increment:**

```
Increment: <one sentence, without "and">
Done when: <behaviour someone can observe; one line per case, errors included>
Not included: <what a reader might expect here, and where it went>
Proof: <the test that fails today, or the check for a change without behaviour>
Assumptions: <only those that would change the result if wrong>
```

List the later increments in one line each; do not plan them in detail.

**5. Attack the plan.** What would a sceptical reviewer ask? What happens with two requests at once, a message delivered twice, a dependency that is down, data that already exists? Is there a smaller version that still helps? Change the plan, not only the wording.

**6. Show it and wait for approval,** unless the human has already approved this increment. If the work later turns out different from the plan, stop and come back here.
