#!/usr/bin/env bash
# Fails when a coverage report under the given folder recorded no covered lines, or there is no
# report. Coverlet sometimes writes all zeros although the tests passed (#149), and uploading that
# makes Qlty report a false coverage drop. Re-running the job clears it.
set -euo pipefail

dir="${1:?usage: check-coverage.sh <results-directory>}"
reports=0
while IFS= read -r -d '' report; do
  reports=$((reports + 1))
  # An lcov "DA:<line>,<hits>" record with at least one hit.
  if ! grep -qE '^DA:[0-9]+,[1-9]' "$report"; then
    echo "::error::$report recorded no covered lines (#149). Re-run this job."
    exit 1
  fi
done < <(find "$dir" -name coverage.info -print0)

if [ "$reports" -eq 0 ]; then
  echo "::error::No coverage.info under $dir."
  exit 1
fi
echo "Checked $reports coverage report(s)."
