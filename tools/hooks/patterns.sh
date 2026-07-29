#!/bin/sh
#
# Secret-detection patterns, shared by pre-commit and selftest.sh.
#
# Kept in their own file so the hook and its tests cannot drift: a pattern that
# is only exercised by the hook is a pattern nobody has ever seen match.
#
# EVERY consumer must use `grep -E` / `sed -E`. These are extended regular
# expressions — intervals are {16,}, and writing \{16,\} (the BRE spelling)
# turns them into literal braces that match nothing, with no error.

# Content: API key shapes. The {16,} tail is what separates a real key from the
# placeholders that legitimately appear in docs and tests (`sk-or-v1-...`,
# `sk-or-v1-EXAMPLE`).
SECRET_PATTERN='sk-or-v1-[A-Za-z0-9_-]{16,}|sk-ant-[A-Za-z0-9_-]{16,}|sk-proj-[A-Za-z0-9_-]{16,}|sk-[A-Za-z0-9]{32,}'

# Filenames that should never be committed whatever they contain. `.example`
# variants are the documented templates and are allowed.
SECRET_NAME_PATTERN='(^|/)(secrets\.(txt|json|php)|\.env(\..*)?$)'

# Replace the body of a key so a diagnostic can quote the offending line without
# writing the secret into terminal scrollback and CI logs.
redact() {
    sed -E 's/(sk-[a-z0-9]*-?v?[0-9]*-?)[A-Za-z0-9_-]{8,}/\1<REDACTED>/g'
}
