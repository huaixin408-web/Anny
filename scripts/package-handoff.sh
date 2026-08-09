#!/usr/bin/env bash
set -euo pipefail

repository_root="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)"
output_root="${1:-$repository_root/artifacts/handoff}"
demo_repository="${2:-$repository_root/../../../testtrack-demo-site}"
dotnet_command="${DOTNET_COMMAND:-dotnet}"

if [[ -n "$(git -C "$repository_root" status --porcelain)" ]]; then
  echo "ERROR: repository has uncommitted changes; commit or stash them before packaging." >&2
  exit 1
fi

commit_sha="$(git -C "$repository_root" rev-parse HEAD)"
short_sha="$(git -C "$repository_root" rev-parse --short HEAD)"
package_date="$(date +%Y%m%d)"
package_name="TestTracking-Handoff-${package_date}-${short_sha}"
package_dir="$output_root/$package_name"

mkdir -p "$package_dir"

"$dotnet_command" build "$repository_root/TestTracking.sln" -c Release --no-restore -m:1 --nodeReuse:false --nologo
"$dotnet_command" test "$repository_root/TestTracking.sln" -c Release --no-build --no-restore -m:1 --nodeReuse:false --nologo

git -C "$repository_root" archive --format=zip --output="$package_dir/TestTracking-source.zip" HEAD
git -C "$repository_root" bundle create "$package_dir/TestTracking-history.bundle" HEAD

demo_status="Not included: demo repository not found or not clean."
if [[ -d "$demo_repository/.git" ]] && [[ -z "$(git -C "$demo_repository" status --porcelain)" ]]; then
  git -C "$demo_repository" archive --format=zip --output="$package_dir/TestTracking-demo-reference.zip" HEAD
  demo_sha="$(git -C "$demo_repository" rev-parse HEAD)"
  demo_status="Included as UI reference only. Commit: $demo_sha"
fi

cat > "$package_dir/MANIFEST.txt" <<EOF
TestTracking internal AI handoff
Generated: $(date -u +%Y-%m-%dT%H:%M:%SZ)
Production repository commit: $commit_sha
Production branch: $(git -C "$repository_root" branch --show-current)
Build: Release build completed successfully during packaging.
Tests: Regular solution tests completed successfully during packaging.
SQL Server integration: Check test output; without TESTTRACKING_SQLSERVER_CONNECTION these tests are skipped and are not considered validated.
Demo: $demo_status
Demo URL: https://testtrack-team-dashboard.ljy1310.chatgpt.site
Security: Archives exclude .git, bin, obj, node_modules, local SDKs and untracked environment files. No real secrets should be stored in tracked files.
EOF

cp "$repository_root/START_HERE.md" "$package_dir/START_HERE.md"

(
  cd "$package_dir"
  shasum -a 256 TestTracking-source.zip TestTracking-history.bundle MANIFEST.txt START_HERE.md > SHA256SUMS.txt
  if [[ -f TestTracking-demo-reference.zip ]]; then
    shasum -a 256 TestTracking-demo-reference.zip >> SHA256SUMS.txt
  fi
)

(
  cd "$output_root"
  zip -q -r "$package_name.zip" "$package_name"
)

echo "$output_root/$package_name.zip"
