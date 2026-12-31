# GitHub checks

The [SDK selection](../global.json) keeps builds on the latest installed stable .NET 10 SDK, even on runners with a newer major version. Run `bash tests/run.sh` as an ordinary Linux user, then `dotnet build Vice.slnx --no-restore -c Release -warnaserror`. Then run the optional image step with Docker, using the CA mount from [deployment](deploy.md) when required.

```sh
docker build -t vice-api:verify .
python3 -Bu tests/container.py
```

The tests create their own temporary PostgreSQL servers. No hosted database, deployment secrets, service accounts or external test users are required.

The image test starts the API read-only with all capabilities dropped, shares a disposable Unix database socket and checks health and login. No ports are published.

The [workflow](../.github/workflows/backend.yml) runs one standard Linux VM per pull request revision and merge group. It cancels superseded PR runs, keeps separate merge groups independent, and tests the event commit, including the combined result in the queue. There is no redundant push or scheduled job. Use **Run workflow** for a manual endurance run. Review CI changes before accepting contributions. Keep untrusted PRs off personal computers and persistent self-hosted runners.

## Verifying the merge queue

[Queue merges to main](https://github.com/speedorg/ViceCore-Codex/rules/30748304) requires a pull request, the merge queue and `backend-verify` from GitHub Actions (app 15368). The queue allows 60 minutes for the check. The job itself times out after 25 minutes.

First verify the effective rules, then inspect recent queue runs.

```sh
gh api repos/speedorg/ViceCore-Codex/rules/branches/main
gh run list --repo speedorg/ViceCore-Codex --event merge_group --limit 5
```

A green pull request is the first check. After enqueueing, look for a second run on the temporary `gh-readonly-queue/main/` branch. Its summary shows the candidate commit and tree. A failed required check removes the entry from the queue. For a successful merge, compare the tree in the summary with the tree of the resulting merge commit.

## Restoring a missing rule

Under **Settings → Rules → Rulesets**, require a pull request and a [merge queue](https://docs.github.com/en/repositories/configuring-branches-and-merges-in-your-repository/configuring-pull-request-merges/managing-a-merge-queue) for `main`. Under **Require status checks to pass**, select **backend-verify** from **GitHub Actions** and save. Keep the job name identical for pull requests and merge groups.

If the queue exists but the required check is missing, an administrator can alternatively apply the [standalone status rule](../.github/rulesets/backend-verify.json) once. Skip this command when the check is already required. It creates a new ruleset.

```sh
gh api --method POST repos/speedorg/ViceCore-Codex/rulesets --input .github/rulesets/backend-verify.json
```

Use standard GitHub-hosted Ubuntu runners on this public repository. Check [billing](https://docs.github.com/en/billing/concepts/product-billing/github-actions) before changing visibility or runner size. No job publishes an image or deploys a service.

## Offline merge rehearsal

From the repo root run `bash tools/check-merge.sh main feature` with **trusted local commits only**, using Git 2.38 or newer. Git computes the prospective tree, stops on conflicts and exports the exact result into a temporary folder for the test suite and Release build. Run the image step separately from the same tree. This leaves branches, index and working tree unchanged. Rerun if either SHA changes. It does not publish a GitHub check.

`python3 -Bu tests/soak.py` measures 256 concurrent login attempts in waves with 16 workers. `python3 -Bu tests/soak.py --seconds 60` repeatedly logs in, checks the account, refreshes and logs out. Both modes raise quotas only on their private test instance, verify stable accounts and final session counts and audit the recovery chain. The timed mode is also available via the manual workflow.
