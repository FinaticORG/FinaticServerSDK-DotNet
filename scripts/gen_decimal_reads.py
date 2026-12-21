#!/usr/bin/env python3
"""Make the generated model converters read decimals without a lossy step (COV15-04).

openapi-generator's csharp generichost converters read a decimal field with
`utf8JsonReader.GetDecimal()`, which throws on a JSON string. The decimal rule
(sdk-conformance/decimal-rule.md) accepts both a JSON number and a JSON string.
Rewrite every call to the hand-written FinaticDecimal.Read, which parses the raw text
into `decimal` either way. Idempotent; runs from scripts/post_generate.sh.
"""
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
changed = 0
for path in sorted((ROOT / "src/Finatic.Server/Model").glob("*.cs")):
    text = path.read_text()
    new = text.replace("utf8JsonReader.GetDecimal()", "global::Finatic.Server.FinaticDecimal.Read(ref utf8JsonReader)")
    if new != text:
        path.write_text(new)
        changed += 1
print(f"decimal reads: {changed} model files")
