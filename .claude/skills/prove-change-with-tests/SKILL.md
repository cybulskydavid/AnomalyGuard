---
name: prove-change-with-tests
description: Prove that a test really checks a change, by seeing it fail for the right reason without the change and pass with it. Use for every bug fix and behaviour change, and when adding tests to existing code. Skip for docs and formatting.
---

# Prove the change with tests

A test that has never failed proves nothing.

**1. Choose the cheapest test that can catch the mistake.**

| What can go wrong | Where |
|---|---|
| A rule, validation or calculation | a test that calls the code directly, e.g. `TransactionContextTests.cs`, `src/anomaly-worker/tests` |
| SQL, locking, HTTP status or body | a test with `AnomalyGuardApiFactory` (real PostgreSQL) |
| A message both services must agree on | `tests/contracts` with a test on each side |
| Dapr, Redis, Compose, the calls between services | a scenario in `tests/e2e/run_e2e.py` |

Add to an existing test if it is about the same thing. Do not test the framework, or the same path twice.

**2. See it fail.** Run the new test without the change and read the message. It must fail on your assertion, with the old behaviour. A compile error, a timeout or a missing fixture does not count.

**3. Make it pass** with the smallest change, then run all checks for that part.

**4. Break it on purpose** when the test passes without any change, or the rule has several conditions. Work on a committed state or in a separate clone. Remove one condition at a time, e.g. the tenant filter, the status check, the limit, and run the tests. Each breakage must fail the test meant for it. One that survives is a missing test, or a condition nobody needs. Restore the code and check that `git status` is clean.

**5. Look for false comfort:**
- Would it still pass if the feature did nothing?
- Does the test data reach the limit it claims to test, on both sides?
- Does it wait for a condition, or sleep and hope?
- Does it depend on the order of tests, the clock or leftovers of another run?
- Does a race test force the order of events (see `TestSynchronization.cs`), or rely on luck?

**Report** which tests you saw fail and why, what you broke on purpose, and what you could not run.
