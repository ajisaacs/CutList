#!/usr/bin/env bash
# Scans a local container image for known vulnerabilities in its OS and .NET packages.
# Fails on high or critical findings that have a fix, and whenever the scan cannot run.
# Accept a finding by adding its id, with the reason, to .trivyignore.
set -euo pipefail

image="${1:?usage: tools/scan-image.sh IMAGE}"
root="$(cd "$(dirname "$0")/.." && pwd)"
scanner="aquasec/trivy:0.77.0@sha256:6c905f47039ccead7e05e9c452b9a880e02d5a410d7eb6b70fa71fd9f7f54a36"

docker run --rm \
  --volume /var/run/docker.sock:/var/run/docker.sock:ro \
  --volume "$root/.trivyignore:/.trivyignore:ro" \
  "$scanner" image --image-src docker --scanners vuln --ignorefile /.trivyignore \
  --severity HIGH,CRITICAL --ignore-unfixed --no-progress --exit-code 1 "$image"
