#!/bin/sh
# Applies every module's migration bundle, in order, as the owner role.
set -eu
: "${ConnectionStrings__Owner:?ConnectionStrings__Owner is not set}"
for bundle in /bundles/*; do
  echo "Applying $(basename "$bundle")"
  "$bundle" --connection "$ConnectionStrings__Owner"
done
