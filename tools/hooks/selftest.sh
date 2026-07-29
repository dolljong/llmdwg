#!/bin/sh
#
# Exercise the secret patterns against known positives and negatives.
#
# This exists because the first version of the hook used BRE intervals
# (\{16,\}) with grep -E, where they are literal braces. The pattern matched
# nothing, the hook exited 0 on a staged key, and there was no error to notice —
# a security check that silently never fires is worse than none, because it is
# trusted. Nothing here touches git, so it runs anywhere in a second.
#
#     sh tools/hooks/selftest.sh

set -u

. "$(dirname "$0")/patterns.sh"

pass=0
fail=0

# should_match <label> <text>
should_match() {
    if printf '%s\n' "$2" | grep -Eq "$SECRET_PATTERN"; then
        pass=$((pass + 1))
    else
        echo "  FAIL (miss) $1" >&2
        fail=$((fail + 1))
    fi
}

# should_not_match <label> <text>
should_not_match() {
    if printf '%s\n' "$2" | grep -Eq "$SECRET_PATTERN"; then
        echo "  FAIL (false positive) $1" >&2
        fail=$((fail + 1))
    else
        pass=$((pass + 1))
    fi
}

name_should_match() {
    if printf '%s\n' "$2" | grep -Eq "$SECRET_NAME_PATTERN"; then
        pass=$((pass + 1))
    else
        echo "  FAIL (miss) $1" >&2
        fail=$((fail + 1))
    fi
}

name_should_not_match() {
    if printf '%s\n' "$2" | grep -Eq "$SECRET_NAME_PATTERN"; then
        echo "  FAIL (false positive) $1" >&2
        fail=$((fail + 1))
    else
        pass=$((pass + 1))
    fi
}

# The positive samples are assembled at runtime rather than written out.
#
# A file containing literal key-shaped strings is a file the hook refuses to
# commit — the tests would work perfectly and then block themselves. Splitting
# each sample into a prefix and a body means no line here matches the pattern,
# while the concatenation the assertions actually see does. The alternative,
# allowlisting this path in the hook, would carve out exactly one file where a
# real key could hide.
P_OR='sk-or-v1-'
P_ANT='sk-ant-'
P_PROJ='sk-proj-'
P_SK='sk-'
BODY_HEX='0123456789abcdef0123456789abcdef'
BODY_MIX='AbCdEfGhIjKlMnOpQrStUvWxYz0123456789'
BODY_DASH='aaaa-bbbb-cccc-dddd-eeee-ffff'

echo "── content: must be caught ─────────────────"
should_match 'openrouter key'      "const K = \"${P_OR}${BODY_HEX}\";"
should_match 'openrouter, hyphens' "OPENROUTER_API_KEY=${P_OR}${BODY_DASH}"
should_match 'anthropic key'       "Bearer ${P_ANT}api03-${BODY_MIX}"
should_match 'openai project key'  "${P_PROJ}${BODY_MIX}"
should_match 'bare long sk- key'   "key = ${P_SK}${BODY_MIX}012345"
should_match 'inside json'         "{\"authorization\":\"Bearer ${P_OR}${BODY_HEX}\"}"

echo "── content: must NOT be caught ─────────────"
should_not_match 'doc placeholder'   "return 'sk-or-v1-...';"
should_not_match 'test constant'     'private const string RealisticKey = "sk-or-v1-EXAMPLE";'
should_not_match 'the pattern itself' 'SECRET_PATTERN=sk-or-v1-[A-Za-z0-9_-]{16,}'
should_not_match 'env var name only' 'public const string EnvironmentVariable = "OPENROUTER_API_KEY";'
should_not_match 'prose'             '# OpenRouter 키는 저장소에 두지 마세요'
should_not_match 'sdk id'            'model: deepseek/deepseek-v4-flash'

echo "── filenames: must be caught ───────────────"
name_should_match 'secrets.txt'       'secrets.txt'
name_should_match 'nested secrets'    'src/config/secrets.json'
name_should_match 'php secrets'       'deploy/php/api/llm/secrets.php'
name_should_match 'dotenv'            '.env'
name_should_match 'dotenv variant'    'web/.env.production'

echo "── filenames: must NOT be caught ───────────"
name_should_not_match 'example file'  'deploy/php/api/llm/secrets.example.php'
name_should_not_match 'source file'   'src/LlmDwg.Core/Llm/ApiKey.cs'
name_should_not_match 'readme'        'README.md'

echo "── redaction ───────────────────────────────"
redacted=$(printf '%s\n' "K = \"${P_OR}${BODY_HEX}\"" | redact)
case "$redacted" in
    *"$BODY_HEX"*)
        echo "  FAIL redact() leaked the key body" >&2
        fail=$((fail + 1))
        ;;
    *REDACTED*)
        pass=$((pass + 1))
        ;;
    *)
        echo "  FAIL redact() produced: $redacted" >&2
        fail=$((fail + 1))
        ;;
esac

echo
if [ "$fail" -ne 0 ]; then
    echo "selftest FAILED: $fail failed, $pass passed" >&2
    exit 1
fi

echo "selftest OK: $pass passed"
exit 0
