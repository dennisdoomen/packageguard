---
sidebar_label: CI integration
---

# CI integration

PackageGuard is a normal command-line tool, so it runs in any CI system without a plugin. A scan exits with code `1` when a package is denied, which fails the build step. See [exit codes](./usage.md#exit-codes).

## GitHub Actions

This workflow checks the policy, writes a risk report, and uploads the SARIF file to GitHub code scanning. The findings then show up in the **Security** tab of your repository.

```yaml
name: PackageGuard

on: [push, pull_request]

permissions:
  contents: read
  security-events: write # to upload the SARIF file

jobs:
  packageguard:
    runs-on: ubuntu-latest
    steps:
      - uses: actions/checkout@v4

      - uses: actions/setup-dotnet@v4
        with:
          dotnet-version: 9.0.x

      - name: Install PackageGuard
        run: dotnet tool install PackageGuard --global

      - name: Run PackageGuard
        run: packageguard . --restore-interactive false --use-caching --report-risk PackageGuardReports/
        env:
          GITHUB_API_KEY: ${{ secrets.GITHUB_TOKEN }}

      - name: Upload SARIF file
        if: always()
        uses: github/codeql-action/upload-sarif@v3
        with:
          sarif_file: PackageGuardReports
          category: packageguard

      - name: Keep the HTML report
        if: always()
        uses: actions/upload-artifact@v4
        with:
          name: packageguard-report
          path: PackageGuardReports
```

Some notes:

- `--restore-interactive false` makes sure `dotnet restore` never waits for a sign-in prompt.
- `--report-risk PackageGuardReports/` writes the reports to a known folder instead of a temporary one, so the next steps can find them. You can also set the `PACKAGEGUARD_REPORT_DIRECTORY` environment variable.
- `if: always()` uploads the reports even when PackageGuard fails the build.
- Leave out `--report-risk` and the two upload steps if you only want the license check. That run is much faster.

## The GitHub API key

Both license lookups and risk scoring call the GitHub API. Without a key, you hit GitHub's rate limit of 60 requests per hour very quickly. See [Caching and rate limits](./caching-and-rate-limits.md#github-rate-limits).

- In GitHub Actions, the built-in `GITHUB_TOKEN` works, as in the example above. It allows 1,000 requests per hour, shared by all jobs in the repository. If that is not enough, store a personal access token as a secret and use that. It allows 5,000 requests per hour.
- In other CI systems, create a personal access token with the `public_repo` scope, store it as a secret, and expose it as the `GITHUB_API_KEY` environment variable.

## Caching in CI

A CI agent usually starts empty, so every run collects all package data again. To avoid that, either:

- commit the `.packageguard/*.bin` cache files to your repository, as described in [Caching](./caching-and-rate-limits.md#caching), or
- use the cache feature of your CI system for the `.packageguard` folder, for example `actions/cache` in GitHub Actions.

Always pass `--use-caching`, so that PackageGuard reads and updates those files.

Committed cache files get old. Risk data older than 24 hours is collected again, so every run then repeats most of the GitHub requests. The CI cache keeps the files from the previous run instead. In GitHub Actions:

```yaml
- name: Restore PackageGuard cache
  uses: actions/cache/restore@v6
  with:
    path: .packageguard/*.bin
    key: packageguard-cache-${{ github.run_id }}-${{ github.run_attempt }}
    restore-keys: packageguard-cache-

# ... the step that runs PackageGuard with --use-caching ...

- name: Save PackageGuard cache
  if: always()
  uses: actions/cache/save@v6
  with:
    path: .packageguard/*.bin
    key: packageguard-cache-${{ github.run_id }}-${{ github.run_attempt }}
```

Every run saves a new copy, and `restore-keys` makes the next run start from the most recent one. `if: always()` also saves the cache when PackageGuard fails the build.

## Pull requests

Most pull requests change few packages or none, so there is little reason to collect the risk data of all the others again. In a build of a pull request, PackageGuard therefore:

- skips the scan if no file changed that affects the packages or the policy,
- reuses the cached risk data of a package regardless of its age,
- looks up every package version that is not in the cache yet, such as one that the pull request adds or upgrades, and
- still checks the policy for every package, unless it skips the scan.

Reusing cached data only saves time when you pass `--use-caching` and the build [restores the cache](#caching-in-ci) first.

### Detection

GitHub Actions and Azure Pipelines report the target branch of a pull request, so PackageGuard detects it automatically. These options change that:

| Option | Effect |
| --- | --- |
| `--no-pr` | Always run a full scan. |
| `--pr` | Treat the run as a pull request, for example in another CI system. Also turns on `--use-caching`. |
| `--pr-base` | The branch or commit to compare with, for example `--pr --pr-base origin/main`. |

If you pass `--refresh-risk-cache` or `--risk-cache-max-age-hours`, a detected pull request does not change how old the reused risk data may be.

### When the scan is skipped

PackageGuard compares the working directory with the point where the pull request branched off. It runs the scan if one of these files changed anywhere in the repository:

- project and solution files, and `.props` and `.targets` files,
- `NuGet.config`, `global.json` and `packages.lock.json`,
- `package.json`, the lock files of npm, Yarn and pnpm, and their configuration files, and
- the PackageGuard configuration files, including the one you pass with `--config-path`.

It also runs the scan if it cannot determine what changed. Git needs the history for that, so check out the full history:

```yaml
- uses: actions/checkout@v4
  with:
    fetch-depth: 0
```

A scan with `--sbom` is never skipped, because a later step may need the file. For the same reason, a scan with `--report-risk` is only skipped if you pass `--pr` yourself. If you do, only upload the reports when they exist:

```yaml
- name: Upload SARIF file
  if: always() && hashFiles('PackageGuardReports/*.sarif') != ''
```

### Keep a scheduled full scan

:::warning

The scan of a pull request does not find vulnerabilities that were published after a package was cached. Always combine it with a scheduled full scan of your main branch.

:::

Run that scheduled scan with `--refresh-risk-cache`, and save the cache afterwards. New pull requests then start with recent data:

```yaml
on:
  schedule:
    - cron: '0 3 * * *'

# ... restore the cache ...

- name: Run PackageGuard
  run: packageguard . --use-caching --refresh-risk-cache --report-risk PackageGuardReports/

# ... save the cache ...
```

## Adopting a policy step by step

When you add PackageGuard to an existing codebase, or add a new rule, you may get more violations than you can fix at once. To keep the build green while you work through them:

- Set the `PACKAGEGUARD_DENY_AS_WARNING` environment variable in the pipeline, or pass `--treat-deny-as-warning`. Denied packages are then reported as warnings. Known malicious packages still fail the build.
- Put licenses or packages you want to replace in the [`warn` section](./configuration.md#warnings-instead-of-build-failures) instead of `deny`.
- Use [risk exceptions](./risk-gates.md#risk-exceptions) with an `expiresOn` date for risks you accept for now.

## Other checks

- Run [`packageguard dependencies --severity error`](./dependencies.md) to fail the build on redundant package references.
- Add [`--sbom`](./sbom.md) to publish a Software Bill of Materials with every build.
