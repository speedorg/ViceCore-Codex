# GitHub checks

This repository can run entirely locally. Run `bash tests/run.sh` as an ordinary Linux user, then `dotnet build Vice.slnx --no-restore -c Release -warnaserror`. Then run the optional image step with Docker, using the CA mount from [deployment](deploy.md) when required.

```sh
docker build -t vice-api:verify .
python3 -Bu tests/container.py
```

The tests create their own temporary PostgreSQL servers. No hosted database, deployment secrets, service accounts or external test users are required.

The image test starts the API read-only with all capabilities dropped, shares a disposable Unix database socket and checks health and login. No ports are published.

The [workflow](../.github/workflows/backend.yml) runs one standard Linux VM per pull request revision and merge group. It cancels superseded PR runs, keeps separate merge groups independent, and tests the event commit, including the combined result in the queue. There is no redundant push or scheduled job. Use **Run workflow** for a manual endurance run. Review CI changes before accepting contributions. Keep untrusted PRs off personal computers and persistent self-hosted runners.

## Activation by a repository administrator

1. After publishing to the intended repository, allow GitHub Actions with read-only contents permissions and GitHub-hosted standard Linux runners. Do not add secrets. Check [billing](https://docs.github.com/en/billing/concepts/product-billing/github-actions) first. Public repositories generally get free standard runners. Private repositories consume the owner's included minutes and may incur charges. Configure a blocking budget for paid usage or keep Actions disabled until the allowance is confirmed.
2. Get the workflow onto the default branch first. Open a test PR and confirm the check named `backend-verify` appears. In Settings → Rules → Rulesets, protect `main`, require pull requests and that status check from GitHub Actions. Avoid path filters on required workflows.
3. Where [merge queue](https://docs.github.com/en/repositories/configuring-branches-and-merges-in-your-repository/configuring-pull-request-merges/managing-a-merge-queue) is available, require it. Start with build concurrency 1 and a timeout longer than 25 minutes. Confirm a queued PR triggers a fresh `merge_group` run on the merge candidate SHA. Test with a deliberately failing assertion in a throwaway PR and verify it cannot merge.
4. Where queue access is unavailable, require branches to be up to date and merge one green PR at a time. That fallback requires a fresh check after each base update. It does not provide a hosted queue.

GitHub currently documents queue support for public organization repositories and eligible Enterprise Cloud organization repositories. The YAML cannot enable repository rules or grant plan features. No hosted run is implied by a successful local build.

## Offline merge rehearsal

From the repo root run `bash tools/check-merge.sh main feature` with **trusted local commits only**, using Git 2.38 or newer. Git computes the prospective tree, stops on conflicts and exports the exact result into a temporary folder for the test suite and Release build. Run the image step separately from the same tree. This leaves branches, index and working tree unchanged. Rerun if either SHA changes. It does not publish a GitHub check.

`python3 -Bu tests/soak.py` measures 256 concurrent login attempts in waves with 16 workers. `python3 -Bu tests/soak.py --seconds 60` repeatedly logs in, checks the account, refreshes and logs out. Both modes raise quotas only on their private test instance, verify stable accounts and final session counts and audit the recovery chain. The timed mode is also available via the manual workflow.
